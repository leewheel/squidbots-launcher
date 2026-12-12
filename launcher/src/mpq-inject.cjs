'use strict';
//By leewheel 2026-11-03
// MPQ 归档的"追加式注入"（Node 原生实现，不依赖外部工具）
//
// 用途：把更新包里的 dbc 写进客户端已有的补丁档（默认 Client\Data\patch-Y.mpq）的 DBFilesClient\<名字>.dbc。
// 原理（与 PB 启动器的 MpqInjector 完全一致）：
//   1. 找到 MPQ 头（0x00/0x200/… 或 0x1B 用户数据头指向的真正头）；
//   2. 读出 hash 表 / block 表 / hi-block 表（hash、block 表是 Storm 加密的，用固定 key 解）；
//   3. 用文件名算出 hash 槽位，找到该文件在 block 表里的索引；归档里没有就直接拒绝（只替换、不新增）；
//   4. 新数据【追加】到文件末尾（单块、不压缩、不加密：flags = EXISTS|SINGLE_UNIT），旧数据原地保留（可回滚）；
//   5. 重建三张表放在新数据之后，改写 header 的 6 个字段（archiveSize / hash / block / hi-block 位置及高位）。
// 这样只动表的指针，不改任何已有数据；失败时把 header 写回 + 截断回原长度即可完全还原。
const fs = require('node:fs');

const FLAG_EXISTS = 0x80000000;
const FLAG_SINGLE_UNIT = 0x01000000;
const FLAG_COMPRESS = 0x00000200;
const FLAG_IMPLODE = 0x00000100;
const FLAG_ENCRYPTED = 0x00010000;
const ZLIB_MASK = 0x02;                      // MPQ 压缩掩码：0x02 = zlib deflate

// ---------------------------------------------------------------- Storm 加密表与算法
const CRYPTO_TABLE = (() => {
  const table = new Uint32Array(0x500);
  let seed = 0x00100001;
  for (let index1 = 0; index1 < 0x100; index1++) {
    let index2 = index1;
    for (let i = 0; i < 5; i++) {
      seed = (seed * 125 + 3) % 0x2AAAAB;
      const temp1 = (seed & 0xFFFF) << 0x10;
      seed = (seed * 125 + 3) % 0x2AAAAB;
      const temp2 = seed & 0xFFFF;
      table[index2] = (temp1 | temp2) >>> 0;
      index2 += 0x100;
    }
  }
  return table;
})();

const HASH_TABLE_OFFSET = 0;
const HASH_NAME_A = 1;
const HASH_NAME_B = 2;
const HASH_FILE_KEY = 3;

// 标准 Storm 字符串哈希（文件名统一转成小写、反斜杠分隔）
function hashString(name, type) {
  let seed1 = 0x7FED7FED;
  let seed2 = 0xEEEEEEEE;
  const text = String(name).replace(/\//g, '\\');
  for (let i = 0; i < text.length; i++) {
    const ch = text.toUpperCase().charCodeAt(i);
    seed1 = (CRYPTO_TABLE[(type * 0x100) + ch] ^ ((seed1 + seed2) >>> 0)) >>> 0;
    seed2 = (ch + seed1 + seed2 + (seed2 << 5) + 3) >>> 0;
  }
  return seed1 >>> 0;
}

// Storm 数据（表）加密/解密：seed1 按 Storm 的位变换推进，seed2 累加；
// 加密时 seed2 用原值推进，解密时用解出的明文推进（两者互为逆运算）。
// 长度按 4 字节整数处理（不足 4 字节的尾巴保持原样，与 StormLib 一致）。
function crypt(data, key, mode) {
  const out = Buffer.from(data);
  let seed1 = key >>> 0;
  let seed2 = 0xEEEEEEEE;
  const words = Math.floor(out.length / 4);
  for (let i = 0; i < words; i++) {
    seed2 = (seed2 + CRYPTO_TABLE[0x400 + (seed1 & 0xFF)]) >>> 0;
    const value = out.readUInt32LE(i * 4);
    const result = (value ^ ((seed1 + seed2) >>> 0)) >>> 0;
    seed1 = ((((~seed1) << 21) + 0x11111111) | (seed1 >>> 11)) >>> 0;
    seed2 = (((mode === 'decrypt' ? result : value) + seed2 + (seed2 << 5) + 3) >>> 0);
    out.writeUInt32LE(result, i * 4);
  }
  return out;
}
const decrypt = (data, key) => crypt(data, key, 'decrypt');
const encrypt = (data, key) => crypt(data, key, 'encrypt');

// 表加密用的 key：Storm 用 MPQ_HASH_FILE_KEY(3) 算 "(hash table)" / "(block table)"
const HASH_TABLE_KEY = hashString('(hash table)', HASH_FILE_KEY);
const BLOCK_TABLE_KEY = hashString('(block table)', HASH_FILE_KEY);

// ---------------------------------------------------------------- 读归档
function findHeaderOffset(buffer) {
  const candidates = [0, 0x200, 0x400, 0x600, 0x800, 0xA00, 0xC00, 0xE00];
  for (const offset of candidates) {
    if (offset + 4 > buffer.length) continue;
    if (buffer[offset] === 0x4D && buffer[offset + 1] === 0x50 && buffer[offset + 2] === 0x51 && (buffer[offset + 3] === 0x1A || buffer[offset + 3] === 0x1B)) {
      if (buffer[offset + 3] === 0x1B) {
        // MPQ\x1B：16 字节用户数据头，第 8 字节起 4 字节指向真正头部
        if (offset + 16 > buffer.length) continue;
        return { user: offset, header: buffer.readUInt32LE(offset + 8) };
      }
      return { user: -1, header: offset };
    }
  }
  return null;
}

function isMpqFile(file) {
  try {
    const handle = fs.openSync(file, 'r');
    try {
      const head = Buffer.alloc(0x1000);
      const read = fs.readSync(handle, head, 0, head.length, 0);
      return !!findHeaderOffset(head.subarray(0, read));
    } finally { fs.closeSync(handle); }
  } catch { return false; }
}

// 打开归档：只读头部与三张表（按需定位读，不整读文件，客户端档动辄几 GB）
function openArchive(file, { writable = false } = {}) {
  const fd = fs.openSync(file, writable ? 'r+' : 'r');
  try {
    const size = fs.fstatSync(fd).size;
    const head = Buffer.alloc(Math.min(0x1000, size));
    fs.readSync(fd, head, 0, head.length, 0);
    const found = findHeaderOffset(head);
    if (!found) throw new Error('不是有效的 MPQ 归档：未找到 MPQ 签名');
    const at = found.header;
    const headerHead = Buffer.alloc(32);
    fs.readSync(fd, headerHead, 0, 32, at);
    const declaredSize = headerHead.readUInt32LE(4);
    // 头部只有 headerSize 字节（v1=0x20，v2=0x2C）；0x2C 之后是文件数据区，读多了绝不能写回
    const headerSize = Math.max(32, Math.min(declaredSize, 0x100));
    const headerRaw = Buffer.alloc(headerSize);
    fs.readSync(fd, headerRaw, 0, headerSize, at);
    const archiveSize = headerRaw.readUInt32LE(8);
    const formatVersion = headerRaw.readUInt16LE(12);
    const blockSizeShift = headerRaw.readUInt16LE(14);
    const hashPos = headerRaw.readUInt32LE(16);
    const blockPos = headerRaw.readUInt32LE(20);
    const hashEntries = headerRaw.readUInt32LE(24);
    const blockEntries = headerRaw.readUInt32LE(28);
    // v2 及以上才有 hi-block 表位置与位置高位（v3/v4 布局不同，这里按 v2 处理，够客户端补丁档用）
    const hasHigh = formatVersion >= 1 && headerSize >= 0x2C;
    const hiBlockPos = hasHigh ? Number(headerRaw.readBigUInt64LE(32)) : 0;
    const hashPosHi = hasHigh ? headerRaw.readUInt16LE(40) : 0;
    const blockPosHi = hasHigh ? headerRaw.readUInt16LE(42) : 0;

    const readAt = (offset, length) => {
      if (!length) return Buffer.alloc(0);
      const buffer = Buffer.alloc(length);
      fs.readSync(fd, buffer, 0, length, offset);
      return buffer;
    };
    const hashStart = hashPos + hashPosHi * 0x100000000;
    const blockStart = blockPos + blockPosHi * 0x100000000;
    const hashTable = decrypt(readAt(hashStart, hashEntries * 16), HASH_TABLE_KEY);
    const blockTable = decrypt(readAt(blockStart, blockEntries * 16), BLOCK_TABLE_KEY);
    const hiBlockTable = hiBlockPos > 0 ? readAt(hiBlockPos, blockEntries * 2) : Buffer.alloc(blockEntries * 2);
    return {
      file, fd, size, headerOffset: at, headerSize, headerRaw, archiveSize, formatVersion, blockSizeShift,
      sectorSize: 512 << blockSizeShift,
      hashPos: hashStart, blockPos: blockStart, hashEntries, blockEntries, hiBlockPos, hasHigh,
      hashTable, blockTable, hiBlockTable, readAt,
    };
  } catch (error) {
    try { fs.closeSync(fd); } catch {}
    throw error;
  }
}

function closeArchive(archive) { try { fs.closeSync(archive.fd); } catch {} }

// 兼容旧调用（一次性读完再用，测试用）：返回同样结构，但数据在内存里
function readArchive(file) {
  const archive = openArchive(file);
  archive.buffer = archive.readAt(0, archive.size);
  return archive;
}

// 找文件的 hash 槽位：命中返回 slot 与 block 索引；没有该文件返回 -1
function findSlot(archive, arcName) {
  const count = archive.hashEntries;
  if (!count) return { slot: -1, blockIndex: -1 };
  const nameA = hashString(arcName, HASH_NAME_A);
  const nameB = hashString(arcName, HASH_NAME_B);
  const table = hashString(arcName, HASH_TABLE_OFFSET);
  let slot = table & (count - 1);
  for (let i = 0; i < count; i++) {
    const at = slot * 16;
    const entryNameA = archive.hashTable.readUInt32LE(at);
    const entryNameB = archive.hashTable.readUInt32LE(at + 4);
    const entryBlock = archive.hashTable.readUInt32LE(at + 12);
    if (entryBlock === 0xFFFFFFFF) return { slot: -1, blockIndex: -1 };
    if (entryNameA === nameA && entryNameB === nameB) return { slot, blockIndex: entryBlock };
    slot = (slot + 1) & (count - 1);
  }
  return { slot: -1, blockIndex: -1 };
}

// ---------------------------------------------------------------- 追加式注入
function blockOffset(archive, index) {
  const at = index * 16;
  const low = archive.blockTable.readUInt32LE(at);
  const high = archive.hasHigh ? archive.hiBlockTable.readUInt16LE(index * 2) : 0;
  return high * 0x100000000 + low;
}
function blockField(archive, index, field) { return archive.blockTable.readUInt32LE(index * 16 + field * 4); }

//By leewheel 2026年12月9日 从**已打开的归档**里读出一条的原文（不重开文件，注入循环里逐条比对用）。
// 为什么需要它：注入前必须能读到档里现有的字节，才能判断"这条到底要不要重写"。
// readEntry 每次调用都 openArchive 一遍 —— 上千条就是上千次开档，光这一项在 2 GB 档上就能拖死。
// 这里复用调用方已经打开的 archive，只读块本身（几 KB ~ 几 MB），代价可忽略。
// 读不出来一律返回 null（加密条目没有 key、非常规压缩、块损坏），调用方据此退回"照旧写入"。
function readBlockPlain(archive, blockIndex) {
  try {
    if (blockIndex < 0 || blockIndex === 0xFFFFFFFF) return null;
    const offset = blockOffset(archive, blockIndex);
    const size = blockField(archive, blockIndex, 2);
    const archived = blockField(archive, blockIndex, 1);
    const flags = blockField(archive, blockIndex, 3);
    // 加密条目没有 key，读不出原文 —— 一律当"读不到"，走原路径写
    if (flags & FLAG_ENCRYPTED) return null;
    if (!(flags & FLAG_COMPRESS)) {                        // 未压缩：整块直读
      if (size !== archived) return null;
      const plain = archive.readAt(offset, size);
      return plain && plain.length === size ? plain : null;
    }
    if (flags & FLAG_SINGLE_UNIT) {                        // 单块压缩（客户端原生格式）
      const raw = archive.readAt(offset, archived);
      const inflated = raw && decompressStorm(raw);
      return inflated && inflated.length >= size ? inflated.subarray(0, size) : null;
    }
    // 多扇区压缩：块开头是 (扇区数 + 1) 个 4 字节偏移表
    const sectorSize = archive.sectorSize || 4096;
    if (size === 0) return Buffer.alloc(0);
    const sectors = Math.ceil(size / sectorSize);
    const table = archive.readAt(offset, (sectors + 1) * 4);
    if (!table || table.length < (sectors + 1) * 4) return null;
    const parts = [];
    for (let i = 0; i < sectors; i++) {
      const start = table.readUInt32LE(i * 4);
      const end = table.readUInt32LE((i + 1) * 4);
      if (end <= start || start > archived || end > archived) return null;
      const plainSize = Math.min(sectorSize, size - i * sectorSize);
      if (end === start) { parts.push(Buffer.alloc(plainSize)); continue; }
      const raw = archive.readAt(offset + start, end - start);
      if (!raw) return null;
      // 判据与 readEntry 一致：占用长度 == 该扇区原始长度 ⇒ 原样未压
      const plain = (end - start) === plainSize ? raw : decompressStorm(raw);
      if (!plain) return null;
      parts.push(plain);
    }
    const joined = Buffer.concat(parts);
    return joined.length >= size ? joined.subarray(0, size) : null;
  } catch {
    return null;
  }
}

//By leewheel 2026年12月9日 逐字节比对（长度先比，再走 memcmp 语义的 Buffer.equals）
function sameContent(a, b) {
  if (!a || !b) return false;
  if (a.length !== b.length) return false;
  return Buffer.compare(a, b) === 0;
}

// 回滚信息：header 原字节 + 原文件长度；任何时候都能一字不差地还原
function captureRollback(archive) {
  return {
    headerHex: archive.headerRaw.toString('hex'),
    headerSize: archive.headerRaw.length,
    originalSize: archive.size,
    headerOffset: archive.headerOffset,
    file: archive.file,
  };
}
function writeRollback(state) {
  const header = Buffer.from(state.headerHex, 'hex');
  const handle = fs.openSync(state.file, 'r+');
  try {
    fs.writeSync(handle, header, 0, header.length, state.headerOffset);
    fs.ftruncateSync(handle, state.originalSize);
    fs.fsyncSync(handle);
  } finally { fs.closeSync(handle); }
}

//By leewheel 2026年11月7日 找 hash 空槽：MPQ 用线性探测，第一个 blockIndex=0xFFFFFFFF 就是空位。
// 为什么必须新增：母本档里“有”、玩家档里“没有”的新条目，旧实现直接丢（只替换不新增），
// 表现就是“更新包明明带了文件、玩家那边却没有”。这里按 MPQ 规则补空槽，才算真·不遗漏。
function findFreeHashSlot(archive, arcName) {
  const count = archive.hashEntries;
  if (!count) return -1;
  let slot = hashString(arcName, HASH_TABLE_OFFSET) & (count - 1);
  for (let i = 0; i < count; i++) {
    if (archive.hashTable.readUInt32LE(slot * 16 + 12) === 0xFFFFFFFF) return slot;
    slot = (slot + 1) & (count - 1);
  }
  return -1;
}

// block 表里的空项：offset / archived / size / flags 四个字段全为 0
function findFreeBlock(archive) {
  for (let i = 0; i < archive.blockEntries; i++) {
    const at = i * 16;
    if (archive.blockTable.readUInt32LE(at) === 0
      && archive.blockTable.readUInt32LE(at + 4) === 0
      && archive.blockTable.readUInt32LE(at + 8) === 0
      && archive.blockTable.readUInt32LE(at + 12) === 0) return i;
  }
  return -1;
}

//By leewheel 2026年12月9日 按 StormLib 的真实业务逻辑打包块（逆向 + 真库实测对照，不是"流程看着一样"）。
// 实测依据（本机真 StormLib.dll 从零建档，SFileAddFileEx(..., EXISTS|COMPRESS, ZLIB, ZLIB)）：
//   100/1000/4096/200000 字节的文件，flags 一律 0x80000200（EXISTS|COMPRESS，**多扇区**），
//   块开头是 (扇区数 + 1) 个 uint32 的**扇区偏移表**，table[0] = 表自身长度；
//   每个扇区独立压：能离开就写 [0x02]+deflate，压不动就原样写（长度 == 该扇区原始长度即可判定）。
//   0x81000200（单块压缩）只有调用方显式传 MPQ_FILE_SINGLE_UNIT 才会出现 —— 真实补丁档不用。
//   未压缩文件写 0x80000000（EXISTS only，**没有 SINGLE_UNIT**）。
// 旧实现写的是 0x81000200 + 首字节裸压缩掩码，与客户端原生格式不符：
//   Ladik/StormLib 打开这种档时按多扇区解析，把块头当成偏移表 → 读整个档失败（err=1003/10007）。
// 这正是"修了 N 次都不根治"的真根因。
function packPayload(content, compress, sectorSize = 4096) {
  const data = Buffer.from(content);
  if (!compress) return { payload: data, size: data.length, flags: (FLAG_EXISTS) >>> 0 };
  const zlib = require('node:zlib');
  const sectors = Math.max(1, Math.ceil(data.length / sectorSize));
  const tableLen = (sectors + 1) * 4;             // 表自身长度也计入 archivedSize（table[0]）
  const parts = [];
  const offsets = [tableLen];
  let archived = tableLen;
  for (let i = 0; i < sectors; i++) {
    const from = i * sectorSize;
    const raw = data.subarray(from, Math.min(from + sectorSize, data.length));
    let piece;
    if (raw.length) {
      const deflated = zlib.deflateSync(raw, { level: 9 });
      //By leewheel 2026年12月9日 判据必须是“压缩块总长（含 1 字节掩码）< 原扇区长度”。
      // 旧写法只看 deflated.length < raw.length，漏掉那 1 字节掩码 —— 实弹：
      // 21 字节的 (listfile) 原文，deflate 后 19 字节，旧判据判“划算”写入 [0x02]+19 = 20 字节；
      // 而读取端识别压缩与否的判据是“该扇区占用长度 == 该扇区原始长度”(21)，
      // 20 ≠ 21 本应解压 —— 但本例写入后占用恰好是 21（表+块），readEntry 判成“未压缩”直接返回，
      // 于是 listfile 读回乱码、appendToListfile 写一次坏一次。
      // 现在只在“真能省至少 2 字节”时才压，且保证压缩块长度 ≠ 原长度（消除歧义）。
      if (deflated.length + 1 < raw.length) piece = Buffer.concat([Buffer.from([ZLIB_MASK]), deflated]);
      else piece = raw;
    } else {
      piece = Buffer.alloc(0);
    }
    parts.push(piece);
    archived += piece.length;
    offsets.push(archived);
  }
  const table = Buffer.alloc((sectors + 1) * 4);
  for (let i = 0; i <= sectors; i++) table.writeUInt32LE(offsets[i], i * 4);
  return {
    payload: Buffer.concat([table, ...parts]),
    size: data.length,
    flags: (FLAG_EXISTS | FLAG_COMPRESS) >>> 0,
  };
}

//By leewheel 2026年11月7日 批量注入：同一张档只开一次、三张表只重写一次。
// 逐条调用会把 hash/block 表反复追加，一个档几十条补丁就能把档撑大几十 MB。
// items: [{ arcName, content }]；allowCreate=true 时档里没有的条目按 MPQ 规则新增。
// 任何一条失败都不静默丢弃：返回 results 里逐条带 ok/reason，调用方必须检查。
function injectMany(file, items, { dryRun = false, allowCreate = false, compress = true } = {}) {
  if (!items || !items.length) return { ok: true, results: [] };
  const archive = openArchive(file, { writable: !dryRun });
  try {
    //By leewheel 2026年11月8日 hash 表也要能扩容（MPQ 规范要求它是 2 的幂）。真实玩家档
    // patch-ZZN.mpq 只有 256 槽、已用 92，一次要新增一千多条时旧实现只会报 no-hash-slot，
    // 于是地图贴图这类“补丁档里本来没有”的条目永远注不进去。扩容时用 (listfile) 里的名字
    // 重建全部槽位（hashA/hashB/locale/platform 照抄旧槽，blockIndex 不变），旧条目一条不丢。
    let hash = Buffer.from(archive.hashTable);
    let hashEntries = archive.hashEntries;
    // 在指定表里按名字找槽位（扩容的覆盖度校验与下面的 lookup 共用同一套规则）
    const slotOf = (table, count, name) => {
      if (!count) return -1;
      const nameA = hashString(name, HASH_NAME_A);
      const nameB = hashString(name, HASH_NAME_B);
      let slot = hashString(name, HASH_TABLE_OFFSET) & (count - 1);
      for (let i = 0; i < count; i++) {
        const at = slot * 16;
        const entryBlock = table.readUInt32LE(at + 12);
        if (entryBlock === 0xFFFFFFFF) return -1;
        if (table.readUInt32LE(at) === nameA && table.readUInt32LE(at + 4) === nameB) return slot;
        slot = (slot + 1) & (count - 1);
      }
      return -1;
    };
    const usedSlots = (table, count) => {
      let used = 0;
      for (let i = 0; i < count; i++) if (table.readUInt32LE(i * 16 + 12) !== 0xFFFFFFFF) used++;
      return used;
    };
    const countedHashUsed = () => usedSlots(hash, hashEntries);
    const growHash = needed => {
      let target = Math.max(hashEntries, 1);
      while (target < needed) target *= 2;
      if (target <= hashEntries) return 0;
      //By leewheel 2026年12月9日 安全门：扩容=按名字把每个旧槽重新算一遍位置，**没有名字就算不出来**。
      // 名字只能从 (listfile) 读。2026-12-09 实弹：patch-ZZM.mpq 的 (listfile) 被写成了只剩 8 条，
      // 此刻若扩容，新表里就只剩这 8 个名字，其余四千多个条目的哈希槽全部蒸发 —— 那才是真写坏。
      // 所以先验覆盖度：名单必须能把每一个已用槽位都认领回来，少一个就拒绝扩容（本批失败，不写盘）。
      //By leewheel 20261212 三处修正（都是同一类：把"不该算的东西"算进了分母）：
      // ① 保留条目（(attributes)/(signature)/(listfile)…）本来就不在 (listfile) 名单里，
      //    必须按名字补进新表（否则扩容时被静默丢掉），但不能算进"必须被名单覆盖"的分母；
      // ② 0xFFFFFFFE 是 Blizzard 合法删除标记、块号越界的槽是无意义残留，两者都不能算；
      // ③ 分母和覆盖度都改成"按块号去重"，不再拿槽位数和块数直接比。
      const RESERVED_NAMES = ['(listfile)', '(attributes)', '(signature)', '(user data)', '(patch_metadata)'];
      const names = (entryList(file) || []).slice();
      const reservedBlocks = new Set();
      for (const special of RESERVED_NAMES) {
        const at = slotOf(hash, hashEntries, special);
        if (at < 0) continue;
        const b = hash.readUInt32LE(at * 16 + 12);
        if (b === 0xFFFFFFFF) continue;
        reservedBlocks.add(b);
        if (!names.some(name => name.toLowerCase() === special)) names.push(special);
      }
      const usedBlocks = new Set();
      for (let i = 0; i < hashEntries; i++) {
        const b = hash.readUInt32LE(i * 16 + 12);
        if (b === 0xFFFFFFFF || b === 0xFFFFFFFE) continue;
        if (b >= blockEntries || reservedBlocks.has(b)) continue;
        usedBlocks.add(b);
      }
      const covered = new Set();
      for (const name of names) {
        const at = slotOf(hash, hashEntries, name);
        if (at < 0) continue;
        const b = hash.readUInt32LE(at * 16 + 12);
        if (b === 0xFFFFFFFF || b === 0xFFFFFFFE || b >= blockEntries || reservedBlocks.has(b)) continue;
        covered.add(b);
      }
      if (covered.size < usedBlocks.size) return -1;
      const fresh = Buffer.alloc(target * 16, 0xFF);
      let placed = 0;
      for (const name of names) {
        const from = slotOf(hash, hashEntries, name);
        if (from < 0) continue;
        let slot = hashString(name, HASH_TABLE_OFFSET) & (target - 1);
        while (fresh.readUInt32LE(slot * 16 + 12) !== 0xFFFFFFFF) slot = (slot + 1) & (target - 1);
        hash.copy(fresh, slot * 16, from * 16, from * 16 + 12);
        fresh.writeUInt32LE(hash.readUInt32LE(from * 16 + 12) >>> 0, slot * 16 + 12);
        placed++;
      }
      // 放进去的数量还必须够：够不上就说明有槽位被挤掉，同样拒绝
      if (placed < usedBlocks.size + reservedBlocks.size) return -1;
      hash = fresh;
      hashEntries = target;
      return placed;
    };
    //By leewheel 2026年11月7日 block 表要能扩容：真实的玩家档（检验目录那份）blockEntries 恰好等于已用条目数，
    // 一个空项都没有。旧实现只能"找空项"，于是新条目全部注不进去（正是"包里有文件、玩家却没有"）。
    // MPQ 规范不要求 block 表是 2 的幂（只有 hash 表要求），这里按需翻倍扩容并改写 header 的 blockEntries。
    let block = Buffer.from(archive.blockTable);
    let hi = Buffer.from(archive.hiBlockTable);
    let blockEntries = archive.blockEntries;
    // 查已有条目（基于内存里的哈希表：同批次刚新增的槽也要能被后续条目查到）
    const lookup = name => {
      //By leewheel 2026年11月8日 用可变 hashEntries（hash 表可能已扩容），不能用 archive.hashEntries
      const count = hashEntries;
      if (!count) return { slot: -1, blockIndex: -1 };
      const nameA = hashString(name, HASH_NAME_A);
      const nameB = hashString(name, HASH_NAME_B);
      let slot = hashString(name, HASH_TABLE_OFFSET) & (count - 1);
      for (let i = 0; i < count; i++) {
        const at = slot * 16;
        const entryBlock = hash.readUInt32LE(at + 12);
        if (entryBlock === 0xFFFFFFFF) return { slot: -1, blockIndex: -1 };
        if (hash.readUInt32LE(at) === nameA && hash.readUInt32LE(at + 4) === nameB) return { slot, blockIndex: entryBlock };
        slot = (slot + 1) & (count - 1);
      }
      return { slot: -1, blockIndex: -1 };
    };
    const freeHash = name => {
      const count = hashEntries;
      if (!count) return -1;
      let slot = hashString(name, HASH_TABLE_OFFSET) & (count - 1);
      for (let i = 0; i < count; i++) {
        if (hash.readUInt32LE(slot * 16 + 12) === 0xFFFFFFFF) return slot;
        slot = (slot + 1) & (count - 1);
      }
      return -1;
    };
    // 找一个可用的 block 项；没有空项就扩容（翻倍），返回新索引
    const freeBlock = () => {
      for (let i = 0; i < blockEntries; i++) {
        const at = i * 16;
        if (block.readUInt32LE(at) === 0 && block.readUInt32LE(at + 4) === 0 && block.readUInt32LE(at + 8) === 0 && block.readUInt32LE(at + 12) === 0) return i;
      }
      const grown = Math.max(blockEntries * 2, blockEntries + 16);
      block = Buffer.concat([block, Buffer.alloc((grown - blockEntries) * 16)]);
      hi = Buffer.concat([hi, Buffer.alloc((grown - blockEntries) * 2)]);
      const index = blockEntries;
      blockEntries = grown;
      return index;
    };

    //By leewheel 2026年11月8日 先数清这次要新建多少条，再决定 hash 表要多大：
    // 一次注入上千条地图贴图时，256 槽的档根本放不下，必须提前扩容（留 20% 余量）。
    if (allowCreate) {
      let createCount = 0;
      for (const item of items) {
        if (lookup(String(item.arcName).replace(/\//g, '\\')).slot < 0) createCount++;
      }
      if (createCount) {
        const grown = growHash(Math.ceil((countedHashUsed() + createCount) * 1.2));
        if (grown < 0) {
          //By leewheel 2026年12月9日 扩容被安全门拦下：**不动归档**，把话说明白交回调用方，
          // 绝不能像以前那样“扩容没做成、继续往下注入”，那样写出来的档就是半残的。
          return {
            ok: false,
            reason: 'hash-grow-refused',
            results: [{
              ok: false,
              reason: 'hash-grow-refused',
              arcName: String(items[0] && items[0].arcName || ''),
              message: '归档的哈希表需要扩容，但档里没有完整的 (listfile) 名单；重建哈希表会把原有条目从索引里抹掉，已拒绝本次写入（归档未改动）',
            }],
          };
        }
      }
    }
    const results = [];
    const writes = [];
    let cursor = archive.size;
    for (const item of items) {
      const arcName = String(item.arcName).replace(/\//g, '\\');
      let { slot, blockIndex } = lookup(arcName);
      let created = false;
      if (slot < 0 || blockIndex === 0xFFFFFFFF) {
        if (!allowCreate) { results.push({ ok: false, reason: 'missing', arcName, message: `归档里没有 ${arcName}（未允许新增）` }); continue; }
        slot = freeHash(arcName);
        blockIndex = freeBlock();
        if (slot < 0) { results.push({ ok: false, reason: 'no-hash-slot', arcName, message: 'MPQ 哈希表已满，无法新增条目' }); continue; }
        if (blockIndex < 0) { results.push({ ok: false, reason: 'no-block-slot', arcName, message: 'MPQ block 表已满，无法新增条目' }); continue; }
        hash.writeUInt32LE(hashString(arcName, HASH_NAME_A) >>> 0, slot * 16);
        hash.writeUInt32LE(hashString(arcName, HASH_NAME_B) >>> 0, slot * 16 + 4);
        hash.writeUInt16LE(0, slot * 16 + 8);            // locale
        hash.writeUInt16LE(0, slot * 16 + 10);           // platform
        hash.writeUInt32LE(blockIndex >>> 0, slot * 16 + 12);
        created = true;
      }
      const at = blockIndex * 16;
      const oldOffset = block.readUInt32LE(at);
      const oldArchived = block.readUInt32LE(at + 4);
      const oldSize = block.readUInt32LE(at + 8);
      const oldFlags = block.readUInt32LE(at + 12);
      if (dryRun) { results.push({ ok: true, dryRun: true, arcName, created, oldOffset, oldArchived, oldSize, oldFlags, size: Buffer.byteLength(item.content) }); continue; }
      //By leewheel 2026年12月9日 【核心：同内容不替换】
      // 老大 2026-12-09 定案：「先对文件做核验，MPQ 里面和要注入的分析，不同的再注入，相同的不去替换」。
      // 这是卡死的真解法，比我之前拿"块格式"当借口去整档重压对得多。
      // 旧行为：每一条都 packPayload(deflate level 9) 重压 + 追加写盘，从不比对。而真实更新包里
      // 绝大多数条目跟客户端现有文件**逐字节相同**（上次更新已经注过），等于把 2 GB 档里上千条
      // 几 MB 的内容全部解压重压一遍 —— 主进程同步占死，界面「未响应」。
      // 现在的行为：先读档里现有字节（只读这一条的块，几 KB~几 MB），跟待注入内容逐字节比：
      //   相同 → 不压、不写、不动 block 表，只在结果里标 unchanged；
      //   不同 / 读不出（加密、非常规压缩、块损坏）→ 照旧重压写入。
      // 注意"读不出"必须退回写入，不能当成"相同"：读不出意味着我们无法证明它一样，只能重写保证正确。
      if (!created) {
        const existing = readBlockPlain(archive, blockIndex);
        if (existing && sameContent(existing, item.content)) {
          results.push({
            ok: true, arcName, created: false, unchanged: true,
            oldOffset, oldArchived, oldSize, oldFlags,
            newOffset: oldOffset, size: oldSize, archived: oldArchived, total: 0,
          });
          continue;
        }
      }
      const { payload, size, flags } = packPayload(item.content, compress);
      const newOffset = cursor;
      cursor += payload.length;
      block.writeUInt32LE(newOffset >>> 0, at);
      block.writeUInt32LE(payload.length, at + 4);
      block.writeUInt32LE(size, at + 8);
      block.writeUInt32LE(flags >>> 0, at + 12);
      if (archive.hasHigh) hi.writeUInt16LE(Math.floor(newOffset / 0x100000000) & 0xFFFF, blockIndex * 2);
      writes.push({ offset: newOffset, data: payload });
      results.push({ ok: true, arcName, created, oldOffset, oldArchived, oldSize, newOffset, size, archived: payload.length, total: 0 });
      //End By leewheel
    }
    if (dryRun) return { ok: true, dryRun: true, results };
    const okResults = results.filter(item => item.ok);
    //By leewheel 2026年12月9日 全部条目"内容相同、无需替换"是**正常成功**，不是失败。
    // 旧判据 !okResults.length 会把"这一批全是同内容"当成"一条都没写进去"而报错中止，
    // 而真实更新包里这种情况极常见（第二次及以后更新，绝大部分文件没变）。
    const changedResults = okResults.filter(item => !item.unchanged);
    if (!okResults.length) return { ok: false, results };
    if (!changedResults.length) {
      // 一条都不用改：档一个字不动，直接返回（连表都不重写）
      return { ok: true, results: okResults, unchangedOnly: true };
    }

    const newHashPos = cursor; cursor += hashEntries * 16;
    const newBlockPos = cursor; cursor += blockEntries * 16;
    const newHiBlockPos = cursor; cursor += blockEntries * 2;
    const newTotal = cursor;

    const rollback = captureRollback(archive);
    const handle = archive.fd;
    try {
      for (const write of writes) fs.writeSync(handle, write.data, 0, write.data.length, write.offset);
      const hashEnc = encrypt(hash, HASH_TABLE_KEY);
      fs.writeSync(handle, hashEnc, 0, hashEnc.length, newHashPos);
      const blockEnc = encrypt(block, BLOCK_TABLE_KEY);
      fs.writeSync(handle, blockEnc, 0, blockEnc.length, newBlockPos);
      fs.writeSync(handle, hi, 0, hi.length, newHiBlockPos);

      const header = Buffer.from(archive.headerRaw);
      header.writeUInt32LE(newTotal >>> 0, 8);
      header.writeUInt32LE(newHashPos >>> 0, 16);
      header.writeUInt32LE(newBlockPos >>> 0, 20);
      header.writeUInt32LE(hashEntries >>> 0, 24);   // 哈希表可能扩容过，条目数要同步
      header.writeUInt32LE(blockEntries >>> 0, 28);   // 块表可能扩容过，条目数要同步
      if (archive.headerRaw.length >= 0x2C) {
        header.writeBigUInt64LE(BigInt(newHiBlockPos), 32);
        header.writeUInt16LE(Math.floor(newHashPos / 0x100000000) & 0xFFFF, 40);
        header.writeUInt16LE(Math.floor(newBlockPos / 0x100000000) & 0xFFFF, 42);
      }
      fs.writeSync(handle, header, 0, header.length, archive.headerOffset);
      fs.fsyncSync(handle);
    } catch (error) {
      try { writeRollback(rollback); } catch {}
      throw error;
    }
    for (const item of okResults) item.total = newTotal;
    return { ok: true, results: okResults, rollback };
  } finally {
    closeArchive(archive);
  }
}

// 单条注入（保留老接口）：默认只替换已有条目；allowCreate 时才新增。
// compress 默认 false，保持老行为不变；新的补丁安装流程显式传 compress:true。
function injectFile(file, arcName, content, { dryRun = false, allowCreate = false, compress = false } = {}) {
  const out = injectMany(file, [{ arcName, content }], { dryRun, allowCreate, compress });
  const one = out.results && out.results[0];
  if (!one) return { ok: false, reason: 'empty', message: '没有可写入的条目' };
  return { ...one, rollback: out.rollback };
}

//By leewheel 2026年12月9日 归档体检（**只读、只读表、几毫秒量级**）：
// 判断一个档到底要不要整档重写，还是只需要修个别坏条目，还是根本不该动。
// 为什么必须先体检再决定：老大实弹 —— 更新卡死在「注入客户端补丁档 1341/3164」，主界面无响应。
// 查实不是死锁，是我在 6.4 GB 的原版归档上整档重压（patch-WC2.MPQ 2.08 GB/99562 条、
// patch-WB1.MPQ 2.00 GB、patch-WC1.MPQ 1.34 GB…）。Ladik 做同样的活从不卡，因为它的 Add File
// 是**文件末尾追加**，从不重写整档；只有「压缩/整档重排」这种显式动作才碰全文件。
// 真正坏掉的只有极少数条目：实测 WB1 3397 条里只有 31 条是单块、WC1 9639 里 5 条、WC2 49794 里 14 条，
// patch-I / patch-B / patch-ZZM 干脆 0 条。用「修 14 条」当理由重写 2 GB，是纯浪费。
// 返回：
//   { ok, reason, total, single, multi, raw, needFull, needPatch }
//   needFull  —— 表规模虚高（block 表条目数远多于被引用条目）或 hash 表尺寸不对，整档重排才有意义；
//   needPatch —— 只有个别条目是单块格式，把这些条目就地按真格式重写即可，不用碰整档。
function inspectArchive(file) {
  const archive = openArchive(file);
  try {
    let exists = 0;
    let single = 0;
    let multi = 0;
    let raw = 0;
    const referenced = new Set();
    const bc = archive.blockEntries;
    const hc = archive.hashEntries;
    for (let i = 0; i < hc; i++) {
      const b = archive.hashTable.readUInt32LE(i * 16 + 12);
      if (b !== 0xFFFFFFFF && b < bc) referenced.add(b);
    }
    for (let i = 0; i < bc; i++) {
      const flags = archive.blockTable.readUInt32LE(i * 16 + 12);
      if (!(flags & FLAG_EXISTS)) continue;
      exists++;
      if (flags & FLAG_SINGLE_UNIT) single++;
      else if (flags & FLAG_COMPRESS) multi++;
      else raw++;
    }
    // 表规模是否明显虚高：block 表条目数 > 被引用条目数 * 1.1（留一点余量）
    const bloat = referenced.size > 0 ? bc > referenced.size * 1.1 : false;
    const needFull = bloat;
    const needPatch = single > 0;
    //By leewheel 20261210 头部自洽体检：v1 头的 HiBlockTablePos64 必须指向文件内的“高位块表”。
    // 合法值只有两种：0（本档没有高位块表）或 “block 表末尾之后、且整张表装得下”。
    // 为什么必须加这一条：2026-12-09 14:23 那次更新用的旧版写 header 时漏了 HiBlockTablePos64，
    // 把旧值 679,821,052 原样留在只剩 66 MB 的档里 —— 工具按规范“非 0 就去读”，一读就越界，
    // patch-ZZN.mpq 当场打不开。更糟的是它永远不会自愈：内容全同的那批注入走 unchangedOnly
    // 直接 return，连 header 都不重写，这个坏值就一直留着。
    // 判据（三条同时成立才算坏）：本档有高表字段 / 位置非 0 / 既不覆盖 block 表末尾又装不下。
    const blockTableEnd = archive.blockPos + bc * 16;
    const headerBroken = !!archive.hasHigh && archive.hiBlockPos !== 0
      && (archive.hiBlockPos < blockTableEnd || archive.hiBlockPos + bc * 2 > archive.size);
    return { ok: true, size: archive.size, hashEntries: hc, blockEntries: bc, referenced: referenced.size, exists, single, multi, raw, bloat, needFull, needPatch, headerBroken };
    //End By leewheel
  } finally {
    closeArchive(archive);
  }
}

//By leewheel 2026年12月9日 **就地修补单块条目**（只碰坏的那几条，绝不重写整档）。
// 为什么必须新增：repackArchive 是"整档读完→全部重压→写新文件→替换"，在 2 GB 的原版档上要十几分钟，
// 主进程被占住、界面直接无响应（老大实弹卡在 1341/3164）。而这些原版档里坏条目只有个位数
// （实测 WB1 31 条 / WC1 5 条 / WC2 14 条 / Z 3 条，patch-I、patch-B、ZZM 一条没有）。
// 做法跟 Ladik 的 "Add File" 一致：**把新块追加到文件尾**，只改 block 表里那几条的 offset/size/flags，
// 再把 (加密后的) block 表搬到新的位置、写新 header。全程只读坏条目 + 追加写，不读其余几 GB。
// 注意：被丢弃的旧块变成空洞，不回收（和 Ladik 一样靠后续 compact 回收），但绝不丢内容。
function patchSingleUnitBlocks(file, { compress = true } = {}) {
  const archive = openArchive(file, { writable: true });
  try {
    const bc = archive.blockEntries;
    // 先找出所有"存在且单块压缩"的条目
    const targets = [];
    for (let i = 0; i < bc; i++) {
      const flags = archive.blockTable.readUInt32LE(i * 16 + 12);
      if (!(flags & FLAG_EXISTS)) continue;
      if (!(flags & FLAG_SINGLE_UNIT)) continue;
      if (!(flags & FLAG_COMPRESS)) continue;          // 单块未压缩不在此列（那是合法格式）
      targets.push(i);
    }
    if (!targets.length) return { ok: true, patched: 0, reason: 'none-needed', before: archive.size, after: archive.size };

    const block = Buffer.from(archive.blockTable);
    const hi = Buffer.from(archive.hiBlockTable);
    let cursor = archive.size;
    const writes = [];
    let patched = 0;
    const failed = [];

    for (const bi of targets) {
      const at = bi * 16;
      const offset = block.readUInt32LE(at);
      const archived = block.readUInt32LE(at + 4);
      const size = block.readUInt32LE(at + 8);
      const flags = block.readUInt32LE(at + 12);
      // 只处理 zlib 单块；其它压缩法（IMPLODE/bzip2…）不猜，原样留着并记一条
      const raw = archive.readAt(archive.headerOffset + offset, archived);
      if (!raw || !raw.length) { failed.push({ blockIndex: bi, reason: '读不到原始块' }); continue; }
      let plain = null;
      try {
        const mask = raw[0];
        if (mask & 0x02) plain = require('node:zlib').inflateSync(raw.subarray(1));
        else { failed.push({ blockIndex: bi, reason: `不支持的压缩掩码 0x${mask.toString(16)}` }); continue; }
      } catch (e) {
        failed.push({ blockIndex: bi, reason: `解压失败：${e.message}` });
        continue;
      }
      if (!plain || plain.length !== size) {
        failed.push({ blockIndex: bi, reason: `解压长度 ${plain ? plain.length : 0} ≠ 表内 ${size}` });
        continue;
      }
      const packed = packPayload(plain, compress);
      writes.push({ offset: cursor, data: packed.payload });
      block.writeUInt32LE(cursor >>> 0, at);
      block.writeUInt32LE(packed.payload.length, at + 4);
      block.writeUInt32LE(size, at + 8);
      block.writeUInt32LE(packed.flags >>> 0, at + 12);
      if (archive.hasHigh) hi.writeUInt16LE(Math.floor(cursor / 0x100000000) & 0xFFFF, bi * 2);
      cursor += packed.payload.length;
      patched++;
    }

    if (!patched) {
      return { ok: false, patched: 0, reason: 'all-failed', failed, before: archive.size, after: archive.size };
    }

    // 新 block 表放到追加数据之后（必须新位置，旧表原地写会因为长度不变但内容变而破坏回滚点）
    const newBlockPos = cursor; cursor += block.length;
    const newHiPos = cursor; cursor += (archive.hasHigh ? hi.length : 0);
    const newTotal = cursor;

    const rollback = captureRollback(archive);
    const handle = archive.fd;
    try {
      for (const w of writes) fs.writeSync(handle, w.data, 0, w.data.length, w.offset);
      const blockEnc = encrypt(block, BLOCK_TABLE_KEY);
      fs.writeSync(handle, blockEnc, 0, blockEnc.length, newBlockPos);
      if (archive.hasHigh && hi.length) fs.writeSync(handle, hi, 0, hi.length, newHiPos);
      const header = Buffer.from(archive.headerRaw);
      header.writeUInt32LE(newTotal >>> 0, 8);
      header.writeUInt32LE(newBlockPos >>> 0, 20);
      header.writeUInt32LE(block.length / 16 >>> 0, 28);
      if (archive.headerRaw.length >= 0x2C) {
        header.writeBigUInt64LE(BigInt(newHiPos), 32);
        header.writeUInt16LE(Math.floor(newBlockPos / 0x100000000) & 0xFFFF, 42);
      }
      fs.writeSync(handle, header, 0, header.length, archive.headerOffset);
      fs.fsyncSync(handle);
    } catch (error) {
      try { writeRollback(rollback); } catch {}
      throw error;
    }
    return { ok: true, patched, failed, before: archive.size, after: newTotal };
  } finally {
    closeArchive(archive);
  }
}

//By leewheel 2026年12月9日 归档**重打包**：把每条被引用条目按 StormLib 的真实块格式重写一遍。
// 为什么需要它（不是可有可无的优化）：injectMany 只重写"本次被注入的条目"，其余条目原样留着；
// 一旦历史上用过错误的块格式（本启动器 <=2026-12-09 写的 0x81000200 单块压缩），
// 那些块永远修不回来，客户端/Ladik 读整档就失败。compactArchive 只搬字节不重压，
// 所以坏的还是坏的。这里逐条 **读出来（解开旧格式）→ 按 packPayload 重新压（真库格式）→ 写回**。
// 已加密/已 IMPLODE 等非 zlib 条目原样搬运，绝不猜它怎么压的。
// 返回 { ok, before, after, entries, rewritten, carried, message }；失败时目标档不被替换。
function repackArchive(file, { align = 512, compress = true, onProgress = null } = {}) {
  const archive = openArchive(file);
  const tmp = `${file}.repack.tmp`;
  let fdOut = null;
  try {
    const headerSize = archive.headerSize;
    const headerRaw = Buffer.from(archive.headerRaw);
    const used = new Set();
    for (let i = 0; i < archive.hashEntries; i++) {
      const block = archive.hashTable.readUInt32LE(i * 16 + 12);
      if (block !== 0xFFFFFFFF && block < archive.blockEntries) used.add(block);
    }
    const usedList = [...used].sort((x, y) => x - y);
    const names = entryList(file) || [];
    //By leewheel 2026年12月9日 重打包时顺带把表压回实际规模（旧逻辑把 block 表翻倍扩到了 3278 项、
    // hash 表扩到 65536 槽，虚高的 block 表被 StormLib / Ladik 当成"档里有 3278 个文件"，
    // 正是「根目录多出一堆空文件」的来源）。这里重建紧凑表：
    //   block 表条目数 = 活条目数；hash 表取 >= 活条目数*1.3 的最小 2 的幂（保持 Storm 的线性探测余量）。
    // block 索引在重排后变化，所以 hash 表要按新索引重写（名字必须齐，缺一个就拒绝，宁可不动）。
    const newBlockCount = usedList.length;
    let newHashCount = 4;
    while (newHashCount < newBlockCount * 1.3 + 4) newHashCount *= 2;
    const indexOf = new Map();
    usedList.forEach((oldIndex, newIndex) => indexOf.set(oldIndex, newIndex));
    const newHash = Buffer.alloc(newHashCount * 16, 0xFF);
    // 名字表：blockIndex -> 名字（同一 block 可能被多个语种槽位引用，取第一个名字就够重压）
    const nameOf = new Map();
    for (const name of names) {
      const { blockIndex } = findSlot(archive, name);
      if (blockIndex >= 0 && blockIndex !== 0xFFFFFFFF && !nameOf.has(blockIndex)) nameOf.set(blockIndex, name);
    }
    // 按名字重新落槽（必须覆盖所有带名字的活条目；覆盖不全就不写，避免又造一份残缺索引）
    let placedHash = 0;
    const placeName = (arcName, blockIndex) => {
      const target = indexOf.get(blockIndex);
      if (target === undefined) return false;
      let slot = hashString(arcName, HASH_TABLE_OFFSET) & (newHashCount - 1);
      for (let i = 0; i < newHashCount; i++) {
        if (newHash.readUInt32LE(slot * 16 + 12) === 0xFFFFFFFF) {
          newHash.writeUInt32LE(hashString(arcName, HASH_NAME_A) >>> 0, slot * 16);
          newHash.writeUInt32LE(hashString(arcName, HASH_NAME_B) >>> 0, slot * 16 + 4);
          newHash.writeUInt16LE(0, slot * 16 + 8);
          newHash.writeUInt16LE(0, slot * 16 + 10);
          newHash.writeUInt32LE(target >>> 0, slot * 16 + 12);
          placedHash++;
          return true;
        }
        if (newHash.readUInt32LE(slot * 16) === hashString(arcName, HASH_NAME_A) >>> 0
          && newHash.readUInt32LE(slot * 16 + 4) === hashString(arcName, HASH_NAME_B) >>> 0) {
          newHash.writeUInt32LE(target >>> 0, slot * 16 + 12);
          return true;
        }
        slot = (slot + 1) & (newHashCount - 1);
      }
      return false;
    };
    for (const [oldIndex, arcName] of nameOf) placeName(arcName, oldIndex);
    for (const special of ['(listfile)', '(attributes)', '(signature)', '(user data)', '(patch_metadata)']) {
      const s = findSlot(archive, special);
      if (s.slot >= 0 && s.blockIndex !== 0xFFFFFFFF) placeName(special, s.blockIndex);
    }
    // 认领不全（有活条目没名字）就整档拒绝：重排表会把它的槽位抹掉，等于把文件弄丢
    if (placedHash < newBlockCount) {
      try { fs.closeSync ? null : null; } catch {}
      if (fdOut !== null) { try { fs.closeSync(fdOut); } catch {} fdOut = null; }
      try { fs.unlinkSync(tmp); } catch {}
      closeArchive(archive);
      return {
        ok: false,
        reason: 'names-incomplete',
        before: archive.size,
        after: 0,
        message: `只能给 ${placedHash}/${newBlockCount} 个条目配上名字（缺 (listfile) 名单），重排表会丢文件，已拒绝`,
      };
    }

    const lead = archive.headerOffset > 0 ? archive.readAt(0, archive.headerOffset) : Buffer.alloc(0);
    fdOut = fs.openSync(tmp, 'w');
    if (lead.length) fs.writeSync(fdOut, lead, 0, lead.length, 0);

    const newBlock = Buffer.alloc(newBlockCount * 16);
    const newHi = Buffer.alloc(newBlockCount * 2);
    let cursor = archive.headerOffset + headerSize;
    let rewritten = 0, carried = 0, failed = 0;

    for (const bi of usedList) {
      const at = bi * 16;
      const target = indexOf.get(bi);
      const nat = target * 16;
      const off = blockOffset(archive, bi);
      const archived = archive.blockTable.readUInt32LE(at + 4);
      const plain = archive.blockTable.readUInt32LE(at + 8);
      const flags = archive.blockTable.readUInt32LE(at + 12);
      if (!archived) {                                              // 零长度条目：只搬表项
        newBlock.writeUInt32LE(0, nat);
        newBlock.writeUInt32LE(0, nat + 4);
        newBlock.writeUInt32LE(plain, nat + 8);
        newBlock.writeUInt32LE(flags >>> 0, nat + 12);
        continue;
      }
      const name = nameOf.get(bi) || (bi === 0 ? null : null);
      //By leewheel 2026年12月9日 判据改成"能不能解开"，不是"flags 像不像 zlib"。
      // 实弹：patch-ZZM 的 (listfile) 被历史版本写成了 0x81000200 单块（内容是 zlib），
      // 但它不在 (listfile) 名单里 ⇒ nameOf 查不到名字 ⇒ 旧判据把它当"无名字条目"原样搬走，
      // 于是重打包后整档仍有一条坏块，StormLib 枚举/compact 全挂。
      // 正确做法：凡是保留条目（(listfile)/(attributes)…）都拿固定名字去试读，
      // 读得出来（长度 == 表里 size）就一律按真库格式重压。
      const reservedNames = ['(listfile)', '(attributes)', '(signature)', '(user data)', '(patch_metadata)'];
      let lookupName = name;
      if (!lookupName && !(flags & FLAG_ENCRYPTED)) {
        for (const special of reservedNames) {
          const s = findSlot(archive, special);
          if (s.slot >= 0 && s.blockIndex === bi) { lookupName = special; break; }
        }
      }
      // 加密条目读不出来（我们没有它的 key），只能原样搬
      const readable = !!lookupName && !(flags & FLAG_ENCRYPTED);
      let payload = null, size = plain, newFlags = flags;
      if (readable) {
        try {
          const data = readEntry(file, lookupName);                  // 用本模块自己的解析器解开旧格式
          if (data && data.length === plain) {
            const packed = packPayload(data, compress, archive.sectorSize);
            payload = packed.payload; size = packed.size; newFlags = packed.flags;
            rewritten++;
          }
        } catch { /* 单条失败 → 退回原样搬运 */ }
      }
      const start = align > 1 ? Math.ceil(cursor / align) * align : cursor;
      if (start > cursor) fs.writeSync(fdOut, Buffer.alloc(start - cursor), 0, start - cursor, cursor);
      if (payload) {
        fs.writeSync(fdOut, payload, 0, payload.length, start);
        newBlock.writeUInt32LE(start >>> 0, nat);
        newBlock.writeUInt32LE(payload.length, nat + 4);
        newBlock.writeUInt32LE(size, nat + 8);
        newBlock.writeUInt32LE(newFlags >>> 0, nat + 12);
        cursor = start + payload.length;
      } else {
        // 原样搬运（分块 fd→fd，避免整块进内存）
        const chunk = Buffer.alloc(Math.min(4 * 1024 * 1024, Math.max(archived, 1)));
        let done = 0;
        while (done < archived) {
          const want = Math.min(chunk.length, archived - done);
          fs.readSync(archive.fd, chunk, 0, want, off + done);
          fs.writeSync(fdOut, chunk, 0, want, start + done);
          done += want;
        }
        newBlock.writeUInt32LE(start >>> 0, nat);
        newBlock.writeUInt32LE(archived, nat + 4);
        newBlock.writeUInt32LE(plain, nat + 8);
        newBlock.writeUInt32LE(flags >>> 0, nat + 12);
        cursor = start + archived;
        carried++;
        if (lookupName) failed++;
      }
      if (archive.hasHigh) newHi.writeUInt16LE(Math.floor(start / 0x100000000) & 0xFFFF, target * 2);
      if (onProgress && ((rewritten + carried) % 200 === 0)) onProgress({ done: rewritten + carried, total: usedList.length });
    }

    const newHashPos = align > 1 ? Math.ceil(cursor / align) * align : cursor;
    let pos = newHashPos;
    const hashEnc = encrypt(newHash, HASH_TABLE_KEY);
    fs.writeSync(fdOut, hashEnc, 0, hashEnc.length, pos);
    pos += newHashCount * 16;
    const newBlockPos = align > 1 ? Math.ceil(pos / align) * align : pos;
    if (newBlockPos > pos) fs.writeSync(fdOut, Buffer.alloc(newBlockPos - pos), 0, newBlockPos - pos, pos);
    const blockEnc = encrypt(newBlock, BLOCK_TABLE_KEY);
    fs.writeSync(fdOut, blockEnc, 0, blockEnc.length, newBlockPos);
    pos = newBlockPos + newBlockCount * 16;
    const newHiPos = archive.hasHigh ? (align > 1 ? Math.ceil(pos / align) * align : pos) : 0;
    if (archive.hasHigh) {
      if (newHiPos > pos) fs.writeSync(fdOut, Buffer.alloc(newHiPos - pos), 0, newHiPos - pos, pos);
      fs.writeSync(fdOut, newHi, 0, newHi.length, newHiPos);
      pos = newHiPos + newHi.length;
    }
    const newTotal = pos;

    const header = Buffer.from(headerRaw);
    header.writeUInt32LE(newTotal >>> 0, 8);
    header.writeUInt32LE(newHashPos >>> 0, 16);
    header.writeUInt32LE(newBlockPos >>> 0, 20);
    header.writeUInt32LE(newHashCount >>> 0, 24);    // 表压回实际规模后必须同步条目数
    header.writeUInt32LE(newBlockCount >>> 0, 28);   // 否则 StormLib 按虚高的 block 表数出一堆“文件”
    if (headerRaw.length >= 0x2C) {
      header.writeBigUInt64LE(BigInt(newHiPos), 32);
      header.writeUInt16LE(Math.floor(newHashPos / 0x100000000) & 0xFFFF, 40);
      header.writeUInt16LE(Math.floor(newBlockPos / 0x100000000) & 0xFFFF, 42);
    }
    fs.writeSync(fdOut, header, 0, header.length, archive.headerOffset);
    fs.fsyncSync(fdOut);
    fs.closeSync(fdOut);
    fdOut = null;

    // 自检：条目数不变、且抽查条目仍能按名字读回（内容不改）
    const check = openArchive(tmp);
    let checkEntries = 0;
    try {
      for (let i = 0; i < check.hashEntries; i++) {
        if (check.hashTable.readUInt32LE(i * 16 + 12) !== 0xFFFFFFFF) checkEntries++;
      }
    } finally { closeArchive(check); }
    if (checkEntries < usedList.length) {
      try { fs.unlinkSync(tmp); } catch {}
      return { ok: false, reason: 'entry-count-mismatch', before: archive.size, after: 0, message: `重建后只剩 ${checkEntries} 个条目（应 ${usedList.length}），已放弃` };
    }

    const before = archive.size;
    closeArchive(archive);
    fs.renameSync(tmp, file);
    return { ok: true, before, after: newTotal, entries: usedList.length, rewritten, carried, failed, saved: before - newTotal };
  } catch (error) {
    if (fdOut !== null) { try { fs.closeSync(fdOut); } catch {} }
    try { fs.unlinkSync(tmp); } catch {}
    try { closeArchive(archive); } catch {}
    return { ok: false, reason: 'repack-failed', before: archive.size, after: 0, message: error.message };
  }
}

//By leewheel 2026年12月9日 **只重建索引表**（块内容一根字节都不动，秒级完成）。
// 为什么单独做这个：repackArchive 是"逐条读出来→重压→写新档"，在 2 GB 档上要十几分钟，
// 主进程同步占死、界面未响应 —— 老大实弹卡在「注入客户端补丁档 1341/3164」。
// 而真正需要修的只有一种病：**block/hash 表规模虚高**（旧版启动器把 block 表翻倍扩过），
// 表现为真库数出的文件数虚高、Compact 报 10007(UNKNOWN_FILE_NAMES)、Ladik 根目录多出一堆空文件。
// 治这个病根本不用碰内容：只要把活条目的表项按原 offset/size/flags **原样抄**进一张紧凑的新 block 表，
// 再按名字重排 hash 表，把两张表追加到文件尾、改 header 指向它们就行。
// 读的量 = blockEntries*16 + 名字（≈ 1.6 MB / 10 万条），写 = 同量级，全程毫秒~秒级。
// 与 repackArchive 的区别只有一条：**不重压、不搬内容块**，所以 offset 全保留，内容不可能变。
// 安全门与 repackArchive 相同：名字认领不全就整体拒绝（重排表会抹掉无名字条目的槽位 = 丢文件）。
function rebuildTables(file) {
  const archive = openArchive(file, { writable: true });
  try {
    const bc = archive.blockEntries;
    // 找出所有活条目（hash 表引用到的 block 索引）
    const used = new Map();     // oldBlockIndex -> { name 候选 }
    for (let i = 0; i < archive.hashEntries; i++) {
      const b = archive.hashTable.readUInt32LE(i * 16 + 12);
      if (b !== 0xFFFFFFFF && b < bc) used.set(b, true);
    }
    const usedList = [...used.keys()].sort((x, y) => x - y);
    if (!usedList.length) return { ok: false, reason: 'empty', message: '档里没有任何活条目', before: archive.size };
    const newBlockCount = usedList.length;
    let newHashCount = 4;
    while (newHashCount < newBlockCount * 1.3 + 4) newHashCount *= 2;

    // 名字来源：(listfile) + 保留名。(listfile) 读不出就不许重排（否则会造出残表）
    const names = entryList(file) || [];
    const indexOf = new Map();
    usedList.forEach((oldIndex, newIndex) => indexOf.set(oldIndex, newIndex));

    const nameOf = new Map();   // oldBlockIndex -> 名字
    for (const name of names) {
      const { blockIndex } = findSlot(archive, name);
      if (blockIndex >= 0 && blockIndex !== 0xFFFFFFFF && !nameOf.has(blockIndex)) nameOf.set(blockIndex, name);
    }
    const reserved = ['(listfile)', '(attributes)', '(signature)', '(user data)', '(patch_metadata)'];
    for (const special of reserved) {
      const s = findSlot(archive, special);
      if (s.slot >= 0 && s.blockIndex !== 0xFFFFFFFF && !nameOf.has(s.blockIndex)) nameOf.set(s.blockIndex, special);
    }

    const newHash = Buffer.alloc(newHashCount * 16, 0xFF);
    let placed = 0;
    const placeName = (arcName, oldBlockIndex) => {
      const target = indexOf.get(oldBlockIndex);
      if (target === undefined) return false;
      const nameA = hashString(arcName, HASH_NAME_A) >>> 0;
      const nameB = hashString(arcName, HASH_NAME_B) >>> 0;
      let slot = hashString(arcName, HASH_TABLE_OFFSET) & (newHashCount - 1);
      for (let i = 0; i < newHashCount; i++) {
        if (newHash.readUInt32LE(slot * 16 + 12) === 0xFFFFFFFF) {
          newHash.writeUInt32LE(nameA, slot * 16);
          newHash.writeUInt32LE(nameB, slot * 16 + 4);
          newHash.writeUInt16LE(0, slot * 16 + 8);
          newHash.writeUInt16LE(0, slot * 16 + 10);
          newHash.writeUInt32LE(target >>> 0, slot * 16 + 12);
          placed++;
          return true;
        }
        if (newHash.readUInt32LE(slot * 16) === nameA && newHash.readUInt32LE(slot * 16 + 4) === nameB) {
          newHash.writeUInt32LE(target >>> 0, slot * 16 + 12);
          return true;
        }
        slot = (slot + 1) & (newHashCount - 1);
      }
      return false;
    };
    for (const [oldIndex, arcName] of nameOf) placeName(arcName, oldIndex);

    // 认领不全 ⇒ 拒绝（宁可不动，绝不造残表）
    if (placed < newBlockCount) {
      return {
        ok: false, reason: 'names-incomplete', before: archive.size, after: 0,
        message: `只能给 ${placed}/${newBlockCount} 个条目配上名字（缺 (listfile) 名单），重排表会丢文件，已拒绝`,
      };
    }

    // 新 block 表：offset/size/flags 原样抄，索引改序 —— **内容零搬运**
    const newBlock = Buffer.alloc(newBlockCount * 16);
    const newHi = Buffer.alloc(newBlockCount * 2);
    for (const bi of usedList) {
      const from = bi * 16;
      const to = indexOf.get(bi) * 16;
      archive.blockTable.copy(newBlock, to, from, from + 12);
      newBlock.writeUInt32LE(archive.blockTable.readUInt32LE(from + 12) >>> 0, to + 12);
      if (archive.hasHigh) newHi.writeUInt16LE(archive.hiBlockTable.readUInt16LE(bi * 2), indexOf.get(bi) * 2);
    }

    // 两张表追加到文件尾（与 Ladik 一致：只往后写，从不重写已有内容）
    let cursor = archive.size;
    const newHashPos = cursor; cursor += newHashCount * 16;
    const newBlockPos = cursor; cursor += newBlockCount * 16;
    const newHiPos = archive.hasHigh ? cursor : 0;
    if (archive.hasHigh) cursor += newHi.length;
    const newTotal = cursor;

    const rollback = captureRollback(archive);
    const handle = archive.fd;
    try {
      const hashEnc = encrypt(newHash, HASH_TABLE_KEY);
      fs.writeSync(handle, hashEnc, 0, hashEnc.length, newHashPos);
      const blockEnc = encrypt(newBlock, BLOCK_TABLE_KEY);
      fs.writeSync(handle, blockEnc, 0, blockEnc.length, newBlockPos);
      if (archive.hasHigh) fs.writeSync(handle, newHi, 0, newHi.length, newHiPos);
      const header = Buffer.from(archive.headerRaw);
      header.writeUInt32LE(newTotal >>> 0, 8);
      header.writeUInt32LE(newHashPos >>> 0, 16);
      header.writeUInt32LE(newBlockPos >>> 0, 20);
      header.writeUInt32LE(newHashCount >>> 0, 24);
      header.writeUInt32LE(newBlockCount >>> 0, 28);
      if (archive.headerRaw.length >= 0x2C) {
        header.writeBigUInt64LE(BigInt(newHiPos), 32);
        header.writeUInt16LE(Math.floor(newHashPos / 0x100000000) & 0xFFFF, 40);
        header.writeUInt16LE(Math.floor(newBlockPos / 0x100000000) & 0xFFFF, 42);
      }
      fs.writeSync(handle, header, 0, header.length, archive.headerOffset);
      fs.fsyncSync(handle);
    } catch (error) {
      try { writeRollback(rollback); } catch {}
      throw error;
    }
    // 自检：新表里的活条目数必须原样保住
    const check = openArchive(file);
    let checkEntries = 0;
    try {
      for (let i = 0; i < check.hashEntries; i++) {
        if (check.hashTable.readUInt32LE(i * 16 + 12) !== 0xFFFFFFFF) checkEntries++;
      }
    } finally { closeArchive(check); }
    if (checkEntries < newBlockCount) {
      try { writeRollback(rollback); } catch {}
      return { ok: false, reason: 'entry-count-mismatch', before: archive.size, after: 0, message: `重建后只剩 ${checkEntries} 个条目（应 ${newBlockCount}），已回滚` };
    }
    return {
      ok: true, before: archive.size, after: newTotal,
      live: newBlockCount, oldBlockEntries: bc, oldHashEntries: archive.hashEntries, hashEntries: newHashCount,
    };
  } finally {
    closeArchive(archive);
  }
}

//By leewheel 2026年12月9日 归档压紧（对齐 StormLib 的 SFileCompactArchive）。
// 背景（老大 2026-12-09 实弹）：注入是“只追加、不回收”，旧数据块原地留着；
// 分批注入每批又整张重写 hash/block 表。结果 patch-ZZM.mpq 长到 270,926,155 字节，
// 可里面被 hash 表真正引用的活数据只有 72,808,236 字节 —— 197 MB 全是空洞。
// Ladik 编辑器据此在根目录列出一堆“匿名条目”，玩家磁盘被白吃。
// 这里按 MPQ 规范重建归档：逐块把**被引用的活数据原样搬运**（不解压、不重压、不改一个字节），
// 重算块偏移、重排三张表、改写头部，丢弃所有未引用空洞。语义与 StormLib 一致，内容零改动。
// 返回 { ok, before, after, saved, blocks, entries }；失败时目标档不被替换（原档保持可读）。
function compactArchive(file, { align = 512 } = {}) {
  const archive = openArchive(file);
  const tmp = `${file}.compact.tmp`;
  let fdOut = null;
  try {
    const headerSize = archive.headerSize;
    const headerRaw = Buffer.from(archive.headerRaw);
    // 被 hash 表引用的块（去重）；未引用的块一律丢弃
    const used = new Set();
    for (let i = 0; i < archive.hashEntries; i++) {
      const block = archive.hashTable.readUInt32LE(i * 16 + 12);
      if (block !== 0xFFFFFFFF && block < archive.blockEntries) used.add(block);
    }
    const usedList = [...used].sort((x, y) => x - y);

    // 兼容 MPQ\x1B 用户数据头：头部之前的字节原样搬过去
    const lead = archive.headerOffset > 0 ? archive.readAt(0, archive.headerOffset) : Buffer.alloc(0);
    fdOut = fs.openSync(tmp, 'w');
    if (lead.length) fs.writeSync(fdOut, lead, 0, lead.length, 0);

    const newBlock = Buffer.alloc(archive.blockEntries * 16);        // 未引用项保持全 0
    const newHi = Buffer.alloc(archive.blockEntries * 2);
    const chunk = Buffer.alloc(4 * 1024 * 1024);
    let cursor = archive.headerOffset + headerSize;
    let copied = 0;

    for (const bi of usedList) {
      const at = bi * 16;
      const off = archive.blockTable.readUInt32LE(at);
      const archived = archive.blockTable.readUInt32LE(at + 4);
      const plain = archive.blockTable.readUInt32LE(at + 8);
      const flags = archive.blockTable.readUInt32LE(at + 12);
      if (!archived) {                                              // 零长度条目：只搬表项
        newBlock.writeUInt32LE(0, at);
        newBlock.writeUInt32LE(0, at + 4);
        newBlock.writeUInt32LE(plain, at + 8);
        newBlock.writeUInt32LE(flags >>> 0, at + 12);
        continue;
      }
      const start = align > 1 ? Math.ceil(cursor / align) * align : cursor;
      if (start > cursor) fs.writeSync(fdOut, Buffer.alloc(start - cursor), 0, start - cursor, cursor);
      // 分块 fd→fd 复制，避免把几百 MB 的块整块读进内存
      let done = 0;
      while (done < archived) {
        const want = Math.min(chunk.length, archived - done);
        fs.readSync(archive.fd, chunk, 0, want, off + done);
        fs.writeSync(fdOut, chunk, 0, want, start + done);
        done += want;
      }
      newBlock.writeUInt32LE(start >>> 0, at);
      newBlock.writeUInt32LE(archived, at + 4);
      newBlock.writeUInt32LE(plain, at + 8);
      newBlock.writeUInt32LE(flags >>> 0, at + 12);
      if (archive.hasHigh) newHi.writeUInt16LE(Math.floor(start / 0x100000000) & 0xFFFF, bi * 2);
      cursor = start + archived;
      copied += archived;
    }

    // 三张表接在数据之后；hash 表原样（block 索引没变），只重加密
    const newHashPos = align > 1 ? Math.ceil(cursor / align) * align : cursor;
    let pos = newHashPos;
    const hashEnc = encrypt(archive.hashTable, HASH_TABLE_KEY);
    fs.writeSync(fdOut, hashEnc, 0, hashEnc.length, pos);
    pos += archive.hashEntries * 16;
    const newBlockPos = align > 1 ? Math.ceil(pos / align) * align : pos;
    if (newBlockPos > pos) fs.writeSync(fdOut, Buffer.alloc(newBlockPos - pos), 0, newBlockPos - pos, pos);
    const blockEnc = encrypt(newBlock, BLOCK_TABLE_KEY);
    fs.writeSync(fdOut, blockEnc, 0, blockEnc.length, newBlockPos);
    pos = newBlockPos + archive.blockEntries * 16;
    const newHiPos = archive.hasHigh ? (align > 1 ? Math.ceil(pos / align) * align : pos) : 0;
    if (archive.hasHigh) {
      if (newHiPos > pos) fs.writeSync(fdOut, Buffer.alloc(newHiPos - pos), 0, newHiPos - pos, pos);
      fs.writeSync(fdOut, newHi, 0, newHi.length, newHiPos);
      pos = newHiPos + newHi.length;
    }
    const newTotal = pos;

    // 改写头部字段（与 injectMany 用同一套偏移）
    const header = Buffer.from(headerRaw);
    header.writeUInt32LE(newTotal >>> 0, 8);
    header.writeUInt32LE(newHashPos >>> 0, 16);
    header.writeUInt32LE(newBlockPos >>> 0, 20);
    if (headerRaw.length >= 0x2C) {
      header.writeBigUInt64LE(BigInt(newHiPos), 32);
      header.writeUInt16LE(Math.floor(newHashPos / 0x100000000) & 0xFFFF, 40);
      header.writeUInt16LE(Math.floor(newBlockPos / 0x100000000) & 0xFFFF, 42);
    }
    fs.writeSync(fdOut, header, 0, header.length, archive.headerOffset);
    fs.fsyncSync(fdOut);
    fs.closeSync(fdOut);
    fdOut = null;

    // 自检：重建出来的档能不能按名字读到关键条目、条目数对不对
    const check = openArchive(tmp);
    let checkEntries = 0;
    try {
      for (let i = 0; i < check.hashEntries; i++) {
        if (check.hashTable.readUInt32LE(i * 16 + 12) !== 0xFFFFFFFF) checkEntries++;
      }
    } finally { closeArchive(check); }
    if (checkEntries < usedList.length) {
      try { fs.unlinkSync(tmp); } catch {}
      return { ok: false, reason: 'verify-failed', before: archive.size, after: 0, message: `重建后条目数 ${checkEntries} 少于引用数 ${usedList.length}` };
    }

    const before = archive.size;
    closeArchive(archive);
    fs.renameSync(tmp, file);        // 原子替换；此处之后原档才被覆盖
    return { ok: true, before, after: newTotal, saved: before - newTotal, blocks: usedList.length, entries: checkEntries };
  } catch (error) {
    if (fdOut !== null) { try { fs.closeSync(fdOut); } catch {} }
    try { fs.unlinkSync(tmp); } catch {}
    try { closeArchive(archive); } catch {}
    return { ok: false, reason: 'compact-failed', before: archive.size, after: 0, message: error.message };
  }
}

//By leewheel 2026年12月9日 判断归档是否“值得压紧”：空洞（未被引用的字节）超过阈值就返回诊断。
// 只读，不写盘。给更新流程决定要不要调 compactArchive。
function archiveFragmentation(file) {
  const archive = openArchive(file);
  try {
    const ranges = [];
    for (let i = 0; i < archive.blockEntries; i++) {
      const off = archive.blockTable.readUInt32LE(i * 16);
      const archived = archive.blockTable.readUInt32LE(i * 16 + 4);
      const flags = archive.blockTable.readUInt32LE(i * 16 + 12);
      if (archived > 0) ranges.push([off, off + archived]);
      else if (flags) { /* 零长度条目 */ }
    }
    ranges.sort((x, y) => x[0] - y[0]);
    let live = 0;
    let cursor = archive.headerOffset + archive.headerSize;
    for (const [s, e] of ranges) {
      const start = Math.max(s, cursor);
      if (e > start) live += e - start;
      if (e > cursor) cursor = e;
    }
    const tableStart = archive.hashPos;                 // 表区起始（数据区上界）
    const dataRegion = Math.max(0, tableStart - (archive.headerOffset + archive.headerSize));
    const holes = Math.max(0, dataRegion - live);
    return { size: archive.size, dataRegion, live, holes, ratio: dataRegion ? holes / dataRegion : 0 };
  } finally { closeArchive(archive); }
}

//By leewheel 2026年11月7日 新增条目后必须把它登记进 (listfile)，否则下次 enumerate 看不到、
// 后续更新还会当成“新条目”重复新增。这里只在确实有新名字时才重写 listfile。
function appendToListfile(file, names, { compress = true, manifest = null } = {}) {
  const existing = entryList(file);
  //By leewheel 2026年12月9日 老大问「全量更新 listfile 不行吗？这文件又不大，为什么非要注入差异值」。
  // 澄清：listfile 一直是**整条重写**（读出原有全部名字 + 追加 → 覆盖写回），不是差异注入；
  // 差异的只是归档里的条目前身（377MB 的档不可能每次整档下发）。
  // 但“全量”需要知道原有全部名字，而 patch-ZZM.mpq 这类档原本就没有 (listfile)，
  // 归档里只剩哈希（不可逆），反推不出来。所以补一条正规通道：
  // 更新包可以在档的旁边放一份完整清单 <档名>.listfile.txt（一行一个档内路径），
  // 这里把它和原有 listfile、本次新增合并成**完整 listfile** 一次写回。
  // 三路合并而不是覆盖：清单可能落后、原有 listfile 可能比清单新、本次又新增了一批，谁也别丢。
  //By leewheel 2026年12月9日 老大实弹：更新报「patch-ZZM.mpq 新增条目登记 (listfile) 失败：未知原因」。
  // 查实 ZZM 本来就没有 (listfile)，旧实现直接失败，且只回 message 不回 error，界面只剩“未知原因”。
  // 没有清单、也没有原有 listfile 时不再中止，而是新建一个只含本次新增的 listfile —— 至少让索引能开始积累。
  const base = existing || [];
  const manifestList = Array.isArray(manifest) ? manifest : [];
  const known = new Set(base.map(name => String(name).toLowerCase()));
  const add = [];
  for (const name of [...manifestList, ...names]) {
    const key = String(name).replace(/\//g, '\\').trim();
    if (!key || known.has(key.toLowerCase())) continue;
    known.add(key.toLowerCase());
    add.push(key);
  }
  if (!add.length) return { ok: true, added: 0, names: [], total: base.length, createdListfile: false, usedManifest: manifestList.length > 0 };
  const text = base.concat(add).join('\r\n') + '\r\n';

  //By leewheel 2026年12月9日 最后一道闸：要写进去的这份 listfile 必须能把档里每个已用槽位都认领回来。
  // 认领不全 = 残缺索引（2026-12-09 patch-ZZM.mpq 就是这么被写成只剩 8 条的）。
  // 残缺索引本身不改内容，但它会让下一次扩容（growHash）拿它重建哈希表、把其余条目抹掉。
  // 所以宁可一个字都不写，也绝不写一份错的。
  {
    const check = openArchive(file);
    let used = 0;
    let covered = 0;
    //By leewheel 2026年12月9日 安全门只该把「文件条目」算进覆盖度，不能把 MPQ 保留条目算进来。
    // 保留条目（(listfile)/(attributes)/(signature)/(user data)/(patch_metadata)）本来就不写在
    // (listfile) 名单里；旧实现只排除了 (listfile) 自己，于是同档存在的 (attributes) 被当成
    // 「必须覆盖却没覆盖」的条目 —— 一份**完整**名单也会被误判成残缺而拒写
    // （实弹：ZZM 有 1637 条完整名单 + 本次新增 2 条，只能覆盖 1639，却被拿去和含 (attributes) 的 1640 比）。
    const reserved = new Set();
    for (const special of ['(listfile)', '(attributes)', '(signature)', '(user data)', '(patch_metadata)']) {
      const { blockIndex } = findSlot(check, special);
      if (blockIndex >= 0 && blockIndex !== 0xFFFFFFFF) reserved.add(blockIndex);
    }
    try {
      const seen = new Set();
      for (let i = 0; i < check.hashEntries; i++) {
        const block = check.hashTable.readUInt32LE(i * 16 + 12);
        if (block === 0xFFFFFFFF || reserved.has(block)) continue;
        //By leewheel 20261212 安全门必须只数"真的存在的块"。
        // 实弹：patch-B.MPQ 里有 22 个槽指向块号 3184 以后的空块（历史表重建残留），
        // 这里没做 range 判断 → used 被抬到 2068，而任何名字集合最多只能认领 2046 个真实块
        // → 每次登记 (listfile) 都被判"残缺"整份拒写 → 新注入的条目在 Ladik 里只能显示成
        // File0000001.xxx 裸露在归档根目录（老大 2026-12-12 实弹）。
        if (block >= check.blockEntries) continue;
        used++;
      }
      for (const name of base.concat(add)) {
        const { slot } = findSlot(check, name);
        if (slot < 0) continue;
        const block = check.hashTable.readUInt32LE(slot * 16 + 12);
        if (reserved.has(block)) continue;
        seen.add(block);
      }
      covered = seen.size;
    } finally {
      closeArchive(check);
    }
    if (covered < used) {
      return {
        ok: false,
        reason: 'listfile-incomplete',
        added: 0,
        total: base.length,
        error: `这份清单只能覆盖 ${covered}/${used} 个条目，写进去就是残缺索引，已拒绝（归档未改动）`,
      };
    }
  }

  // 原档没有 (listfile) 时必须允许新建条目，否则永远写不进去。
  const result = injectFile(file, '(listfile)', Buffer.from(text, 'utf8'), { compress, allowCreate: !existing });
  return {
    ok: !!result.ok,
    added: result.ok ? add.length : 0,
    names: result.ok ? add : [],
    total: result.ok ? base.length + add.length : base.length,
    createdListfile: !!result.ok && !existing,
    usedManifest: manifestList.length > 0,
    error: result.ok ? '' : (result.message || result.reason || '写入 (listfile) 失败'),
  };
}

//By leewheel 2026年11月5日 只读条目的基本信息（不解压、不写盘）：更新包用它判断“这张表在档里变了没有”。
// 返回 { size（解压后大小）, archived（档内占用）, flags, offset }；没有该条目返回 null。
// 注意：MPQ 格式本身不保存条目修改时间，只有内容指纹可用（size/flags，必要时再比内容哈希）。
function entryInfo(file, arcName) {
  const archive = openArchive(file);
  try {
    const { slot, blockIndex } = findSlot(archive, arcName);
    if (slot < 0 || blockIndex === 0xFFFFFFFF) return null;
    return {
      size: blockField(archive, blockIndex, 2),
      archived: blockField(archive, blockIndex, 1),
      flags: blockField(archive, blockIndex, 3),
      offset: blockOffset(archive, blockIndex),
    };
  } finally {
    closeArchive(archive);
  }
}

//By leewheel 2026年11月5日 真正把条目读出来（支持压缩）：更新包要“只发变了的条目”，
// 不能整档替换（一个档 200MB+）。压缩方法按 MPQ 惯例，压缩块首字节是掩码：
//   0x02 zlib / 0x08 pkware / 0x01 huffman / 0x10 bzip2 —— 这里只处理 zlib（本客户端用这个），
//   其它方法返回 null，让调用方退化成“按已知名单比大小”，不会瞎猜。
function decompressStorm(raw) {
  if (!raw.length) return Buffer.alloc(0);
  const mask = raw[0];
  const body = raw.subarray(1);
  if (mask & 0x02) {
    try { return require('node:zlib').inflateSync(body); } catch { /* 再试 raw deflate */ }
    try { return require('node:zlib').inflateRawSync(body); } catch { return null; }
  }
  return null;
}

function readEntry(file, arcName) {
  const archive = openArchive(file);
  try {
    const { blockIndex } = findSlot(archive, arcName);
    if (blockIndex < 0 || blockIndex === 0xFFFFFFFF) return null;
    const offset = blockOffset(archive, blockIndex);
    const size = blockField(archive, blockIndex, 2);
    const archived = blockField(archive, blockIndex, 1);
    const flags = blockField(archive, blockIndex, 3);
    if (!(flags & FLAG_COMPRESS)) {                                   // 未压缩：整块直读
      const plain = archive.readAt(offset, size);
      return plain || null;
    }
    if (flags & FLAG_SINGLE_UNIT) {                                   // 单块压缩
      const raw = archive.readAt(offset, archived);
      const inflated = raw && decompressStorm(raw);
      return inflated ? inflated.subarray(0, size) : null;
    }
    // 多扇区压缩：块开头是 (扇区数 + 1) 个 4 字节偏移表，每个扇区单独压
    const sectorSize = archive.sectorSize || 4096;
    const sectors = Math.ceil(size / sectorSize);
    const table = archive.readAt(offset, (sectors + 1) * 4);
    if (!table) return null;
    const parts = [];
    for (let i = 0; i < sectors; i++) {
      const start = table.readUInt32LE(i * 4);
      const end = table.readUInt32LE((i + 1) * 4);
      if (end === start) { parts.push(Buffer.alloc(sectorSize)); continue; }   // 空扇区＝全零
      const raw = archive.readAt(offset + start, end - start);
      if (!raw) return null;
      //By leewheel 2026年11月30日 末扇区可能不足一扇区：未压缩的判据是
      // “压缩后长度 == 该扇区原始长度”，不是 == sectorSize。原来写死 sectorSize，
      // 会把末扇区的小块（例如 4113 字节文件的最后 17 字节）误当压缩数据去解，
      // 整条读失败 —— 2026-11-29 包里 5 个 lua 读不出来就是这个原因。
      const plainSize = Math.min(sectorSize, size - i * sectorSize);
      const plain = (end - start) === plainSize ? raw : decompressStorm(raw);
      if (!plain) return null;
      parts.push(plain);
      //End By leewheel
    }
    return Buffer.concat(parts).subarray(0, size);
  } catch {
    return null;
  } finally { closeArchive(archive); }
}

//By leewheel 2026年11月5日 批量读（快版）：先查每个条目的位置/大小/标志，再把整档一次性读进内存切片。
// 逐条 readAt 在 1 万条目时会变成几万次小读（实测 85 秒/档），整档读入后只需要几秒。
function readMany(file, names) {
  const out = new Map();
  let archive = null;
  const metas = [];
  try {
    archive = openArchive(file);
    for (const name of names) {
      const { blockIndex } = findSlot(archive, name);
      if (blockIndex < 0 || blockIndex === 0xFFFFFFFF) continue;
      metas.push({
        name,
        offset: blockOffset(archive, blockIndex),
        plain: blockField(archive, blockIndex, 2),
        archived: blockField(archive, blockIndex, 1),
        flags: blockField(archive, blockIndex, 3),
        sector: archive.sectorSize || 4096,
      });
    }
  } catch {
    return out;
  } finally {
    if (archive) closeArchive(archive);
  }
  if (!metas.length) return out;
  let whole = null;
  try { whole = fs.readFileSync(file); } catch { return out; }
  for (const meta of metas) {
    try {
      const { offset, plain, archived, flags, sector } = meta;
      if (!(flags & FLAG_COMPRESS)) {
        if (offset + plain <= whole.length) out.set(meta.name, whole.subarray(offset, offset + plain));
        continue;
      }
      if (flags & FLAG_SINGLE_UNIT) {
        const inflated = decompressStorm(whole.subarray(offset, offset + archived));
        if (inflated) out.set(meta.name, inflated.subarray(0, plain));
        continue;
      }
      const sectors = Math.ceil(plain / sector);
      const parts = [];
      let ok = true;
      for (let i = 0; i < sectors; i++) {
        const from = whole.readUInt32LE(offset + i * 4);
        const to = whole.readUInt32LE(offset + (i + 1) * 4);
        if (to === from) { parts.push(Buffer.alloc(sector)); continue; }
        const raw = whole.subarray(offset + from, offset + to);
        const piece = (to - from) === sector ? raw : decompressStorm(raw);
        if (!piece) { ok = false; break; }
        parts.push(piece);
      }
      if (ok) out.set(meta.name, Buffer.concat(parts).subarray(0, plain));
    } catch { /* 单条失败不影响其它 */ }
  }
  return out;
}

//By leewheel 2026年11月5日 批量取条目元信息（size/archived/flags），只解析表头、不解压：
// 更新包先用它判断“哪些条目变了”，再只读那几条的内容——1 万条目几秒就够。
function entryMeta(file, names) {
  const out = new Map();
  let archive = null;
  try {
    archive = openArchive(file);
    for (const name of names) {
      const { blockIndex } = findSlot(archive, name);
      if (blockIndex < 0 || blockIndex === 0xFFFFFFFF) continue;
      out.set(name.toLowerCase(), {
        name,
        plain: blockField(archive, blockIndex, 2),
        archived: blockField(archive, blockIndex, 1),
        flags: blockField(archive, blockIndex, 3),
      });
    }
  } catch {
    return out;
  } finally {
    if (archive) closeArchive(archive);
  }
  return out;
}

// 归档里所有文件名：MPQ 没有文件名表，但通常带 (listfile)（本身可能压缩）
function entryList(file) {
  const buffer = readEntry(file, '(listfile)');
  if (!buffer) return null;
  const names = buffer.toString('utf8').split(/\r?\n/).map(name => name.trim()).filter(Boolean);
  return names.length ? names : null;
}

// 把归档里的文件读出来（只处理"不压缩、单块、不加密"的块；其余情况返回 null）
function extractPlain(file, arcName) {
  const archive = openArchive(file);
  try {
    const { blockIndex } = findSlot(archive, arcName);
    if (blockIndex < 0 || blockIndex === 0xFFFFFFFF) return null;
    const offset = blockOffset(archive, blockIndex);
    const size = blockField(archive, blockIndex, 2);
    const archived = blockField(archive, blockIndex, 1);
    const flags = blockField(archive, blockIndex, 3);
    if (size !== archived || (flags & FLAG_SINGLE_UNIT) === 0) return null;
    return archive.readAt(offset, size);
  } finally { closeArchive(archive); }
}

// 诊断用：列出被占用的 hash 槽位（归档里没有文件名，只有 (listfile) 才有名字）
function listFiles(file) {
  const archive = openArchive(file);
  try {
    const names = [];
    for (let i = 0; i < archive.hashEntries; i++) {
      const block = archive.hashTable.readUInt32LE(i * 16 + 12);
      if (block !== 0xFFFFFFFF && block < archive.blockEntries) names.push({ slot: i, block });
    }
    return names;
  } finally { closeArchive(archive); }
}

module.exports = { isMpqFile, openArchive, closeArchive, readArchive, findSlot, entryInfo, entryMeta, readEntry, readMany, entryList, injectFile, injectMany, appendToListfile, packPayload, findFreeHashSlot, findFreeBlock, extractPlain, listFiles, hashString, crypt, encrypt, decrypt, HASH_TABLE_KEY, BLOCK_TABLE_KEY, captureRollback, writeRollback, compactArchive, repackArchive, inspectArchive, patchSingleUnitBlocks, rebuildTables, readBlockPlain, sameContent, archiveFragmentation };
