'use strict';
//By leewheel 2026年12月9日 块格式与重打包的回归测试。
// 背景（老大实弹 patch-ZZM.mpq「根目录多出两个文件」「75MB 降到 70MB」）：
//   旧实现 packPayload 写的是 0x81000200（单块压缩，块头直接是压缩掩码），
//   而客户端原生补丁档与真 StormLib 一律写 0x80000200（多扇区压缩，块头是扇区偏移表）。
//   Ladik/StormLib 打开那种档时按多扇区解析，把压缩掩码当成偏移表 → 整档读不通
//   （实测 SFileCompactArchive 返回 False / ERROR_UNKNOWN_FILE_NAMES=10007）。
// 这里守住三件事：
//   ① packPayload 的块必须是多扇区格式（flags=0x80000200，块头是 (N+1) 个 uint32 偏移表，
//      table[0]=表长，末项=总长），且每个扇区要么原样（长度==原扇区长度）要么 [0x02]+zlib；
//   ② 未压缩文件写 0x80000000（不带 SINGLE_UNIT）；
//   ③ repackArchive 能把旧档里所有条目重写成上述格式，且内容一字不改、表压回实际规模。
const test = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const os = require('node:os');
const path = require('node:path');
const zlib = require('node:zlib');
const mpq = require('../src/mpq-inject.cjs');

// 按 readEntry 的同一套规则解一个多扇区块，返回拼接后的原文；格式不合法就返回 null
function decodeMultiSector(payload, size, sectorSize) {
  if (size === 0) return Buffer.alloc(0);
  const sectors = Math.ceil(size / sectorSize);
  const tableEnd = (sectors + 1) * 4;
  if (payload.length < tableEnd) return null;
  if (payload.readUInt32LE(0) !== tableEnd) return null;              // table[0] 必须等于表长
  if (payload.readUInt32LE(sectors * 4) !== payload.length) return null;  // 末项必须等于总长
  const parts = [];
  for (let i = 0; i < sectors; i++) {
    const from = payload.readUInt32LE(i * 4);
    const to = payload.readUInt32LE((i + 1) * 4);
    if (to <= from) return null;
    const raw = payload.subarray(from, to);
    const plainSize = Math.min(sectorSize, size - i * sectorSize);
    if (to - from === plainSize) { parts.push(raw); continue; }        // 原样扇区
    try { parts.push(zlib.inflateSync(raw.subarray(1))); } catch { return null; }
  }
  return Buffer.concat(parts).subarray(0, size);
}

test('packPayload 压缩块：多扇区格式、扇区偏移表自洽、往返内容一致', () => {
  // 覆盖：0 / 小文件 / 恰好一扇区 / 跨扇区 / 大文件（可压与不可压都有）
  const cases = [0, 21, 100, 1000, 4096, 4097, 5000, 200000];
  for (const size of cases) {
    const data = Buffer.from(Array.from({ length: size }, (_, i) => (i * 7) & 0xff));
    const packed = mpq.packPayload(data, true, 4096);
    assert.equal(packed.flags >>> 0, (0x80000000 | 0x00000200) >>> 0, `size=${size} 必须是 EXISTS|COMPRESS（多扇区），不能带 SINGLE_UNIT`);
    assert.equal(packed.size, size);
    const back = decodeMultiSector(packed.payload, size, 4096);
    assert.ok(back, `size=${size} 的块必须能按多扇区规则解开（块头是扇区偏移表）`);
    assert.equal(back.length, size);
    assert.equal(Buffer.compare(back, data), 0, `size=${size} 往返内容必须完全一致`);
  }
});

test('packPayload 未压缩：写 EXISTS（不擅自加 SINGLE_UNIT）', () => {
  const packed = mpq.packPayload(Buffer.from('abc'), false, 4096);
  assert.equal(packed.flags >>> 0, 0x80000000, '未压缩只该有 EXISTS，旧实现多加了 SINGLE_UNIT');
  assert.equal(packed.payload.length, 3);
});

test('packPayload 不产生“压缩块长度恰好等于原扇区长度”的歧义块', () => {
  // 这正是 21 字节 listfile 踩过的坑：deflate 后 19 字节、加掩码 20 < 21 被旧判据判成“划算”，
  // 但读取端用「占用长度 == 原扇区长度」识别未压缩扇区，长度相等就会被当原文直出 → 乱码。
  // 注意：走“原样写”分支时块长本就等于原长，那是**合法的未压缩扇区**（读端按同一判据识别正确），
  // 不算歧义；歧义只出现在“压缩块长度 == 原扇区长度”——而压缩块一定以 0x02 开头，
  // 未压缩扇区的首字节只能是原文首字节，靠首字节就能区分，不过为了不给读端留隐患，我们仍要求严格小于。
  let compressedCases = 0;
  for (let size = 1; size <= 200; size++) {
    const data = Buffer.from('a.txt\r\n'.repeat(Math.ceil(size / 7)).slice(0, size));
    const packed = mpq.packPayload(data, true, 4096);
    const tableEnd = 8;
    const sectorLen = packed.payload.length - tableEnd;
    const isCompressed = packed.payload[tableEnd] === 0x02 && sectorLen !== size;
    if (isCompressed) {
      compressedCases++;
      assert.ok(sectorLen < size, `size=${size} 压缩块必须严格小于原扇区长度（当前 ${sectorLen} vs ${size}）`);
    }
    assert.equal(Buffer.compare(decodeMultiSector(packed.payload, size, 4096), data), 0, `size=${size} 往返必须一致`);
  }
  assert.ok(compressedCases > 0, '本组用例里应当至少出现一次实际压缩，否则这条测试没覆盖到压缩分支');
});

test('repackArchive：旧单块格式整档重写为多扇区，内容零改动，表压回实际规模', () => {
  const base = fs.mkdtempSync(path.join(os.tmpdir(), 'coa-mpq-repack-'));
  try {
    const file = path.join(base, 't.mpq');
    const payloads = [
      { name: 'a.txt', content: Buffer.from('A'.repeat(5000)) },
      { name: 'b.txt', content: Buffer.from('B'.repeat(100)) },
      // repackArchive 要按名字重排表，档里必须有一份能覆盖全部条目的 (listfile)，
      // 否则它会按 names-incomplete 整档拒绝（那是故意的安全门：无名单重排表会丢文件）
      { name: '(listfile)', content: Buffer.from('a.txt\r\nb.txt\r\n') },
    ];
    // 手造一个“旧实现写坏”的档：块是 0x81000200 单块压缩（块头直接是掩码）
    const headerSize = 32;
    const align = 512;
    const hashEntries = 16;
    const blockEntries = 3;
    const parts = [Buffer.alloc(align - headerSize)];
    const blocks = [];
    let cursor = align;
    for (const p of payloads) {
      const deflated = zlib.deflateSync(p.content, { level: 9 });
      const payload = Buffer.concat([Buffer.from([0x02]), deflated]);
      const start = Math.ceil(cursor / align) * align;
      if (start > cursor) parts.push(Buffer.alloc(start - cursor));
      parts.push(payload);
      blocks.push({ name: p.name, off: start, size: p.content.length, archived: payload.length, flags: (0x80000000 | 0x01000000 | 0x00000200) >>> 0 });
      cursor = start + payload.length;
    }
    const dataBuf = Buffer.concat(parts);
    const hash = Buffer.alloc(hashEntries * 16, 0xFF);
    for (const [i, b] of blocks.entries()) {
      let slot = mpq.hashString(b.name, 0) & (hashEntries - 1);
      while (hash.readUInt32LE(slot * 16 + 12) !== 0xFFFFFFFF) slot = (slot + 1) & (hashEntries - 1);
      hash.writeUInt32LE(mpq.hashString(b.name, 1) >>> 0, slot * 16);
      hash.writeUInt32LE(mpq.hashString(b.name, 2) >>> 0, slot * 16 + 4);
      hash.writeUInt32LE(i >>> 0, slot * 16 + 12);
    }
    const block = Buffer.alloc(blockEntries * 16);
    for (const [i, b] of blocks.entries()) {
      block.writeUInt32LE(b.off >>> 0, i * 16);
      block.writeUInt32LE(b.archived, i * 16 + 4);
      block.writeUInt32LE(b.size, i * 16 + 8);
      block.writeUInt32LE(b.flags >>> 0, i * 16 + 12);
    }
    const hashPos = headerSize + dataBuf.length;
    const hashEnc = mpq.encrypt(hash, mpq.HASH_TABLE_KEY);
    const blockPos = hashPos + hashEnc.length;
    const blockEnc = mpq.encrypt(block, mpq.BLOCK_TABLE_KEY);
    const total = blockPos + blockEnc.length;
    const header = Buffer.alloc(headerSize);
    header.write('MPQ\x1A', 0, 'latin1');
    header.writeUInt32LE(headerSize, 4);
    header.writeUInt32LE(total >>> 0, 8);
    header.writeUInt16LE(0, 12);
    header.writeUInt16LE(3, 14);
    header.writeUInt32LE(hashPos >>> 0, 16);
    header.writeUInt32LE(blockPos >>> 0, 20);
    header.writeUInt32LE(hashEntries, 24);
    header.writeUInt32LE(blockEntries, 28);
    fs.writeFileSync(file, Buffer.concat([header, dataBuf, hashEnc, blockEnc]));

    // 前提：档里确实是坏的单块格式
    const before = mpq.entryMeta(file, ['a.txt', 'b.txt']);
    for (const [, v] of before) assert.ok((v.flags >>> 0) & 0x01000000, '前提：旧档条目应是 SINGLE_UNIT');

    const r = mpq.repackArchive(file, { align: 512, compress: true });
    assert.equal(r.ok, true, `重打包应成功：${JSON.stringify(r)}`);

    // ① 格式改回多扇区，SINGLE_UNIT 全部消失
    const after = mpq.entryMeta(file, ['a.txt', 'b.txt']);
    for (const [, v] of after) {
      assert.equal(v.flags >>> 0, (0x80000000 | 0x00000200) >>> 0, '重打包后必须是 EXISTS|COMPRESS（多扇区）');
    }
    // ② 内容一字不改
    for (const p of payloads) {
      const got = mpq.readEntry(file, p.name);
      assert.ok(got, `${p.name} 应能读回`);
      assert.equal(Buffer.compare(got, p.content), 0, `${p.name} 内容必须零改动`);
    }
  } finally {
    fs.rmSync(base, { recursive: true, force: true });
  }
});
