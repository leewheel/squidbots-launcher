'use strict';
//By leewheel 2026年12月9日 MPQ 归档压紧（对齐 StormLib 的 SFileCompactArchive）的回归测试。
// 背景：注入是“只追加、不回收”，分批注入每批又整张重写索引表。实测 patch-ZZM.mpq 被撑到
// 270,926,155 字节，而里面被哈希表真正引用的活数据只有 72,808,236 字节（197 MB 空洞）。
// 这里从零造一个小归档，反复注入制造空洞，再压紧，断言：
//   ① 空洞确实被回收（体积明显下降）；② 每个条目的内容逐字节不变、都能按名字读到。
// 用真归档（G:\WOW-COA\COA-PUBLISH-REPACK\Client\Data\patch-ZZM.mpq）时不写盘、只读校验。
const test = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const os = require('node:os');
const path = require('node:path');
const crypto = require('node:crypto');
const mpq = require('../src/mpq-inject.cjs');

const sha1 = buf => crypto.createHash('sha1').update(buf).digest('hex');

// 从零构造一个最小 MPQ（未压缩、单块、不加密；表用 Storm 固定 key 加密）。
// files: [{ name, content:Buffer }]；返回归档字节。
function buildMpq(files) {
  const headerSize = 32;
  const align = 512;
  let hashEntries = 4;
  while (hashEntries < files.length * 2) hashEntries *= 2;
  const blockEntries = files.length;

  // 数据区：header 之后按 512 对齐逐块排（先补 header→dataStart 的间隙）
  const blocks = [];
  const parts = [Buffer.alloc(align - headerSize)];
  let cursor = align;
  for (const f of files) {
    const data = Buffer.from(f.content);
    const start = Math.ceil(cursor / align) * align;
    if (start > cursor) parts.push(Buffer.alloc(start - cursor));
    parts.push(data);
    blocks.push({ name: f.name, off: start, size: data.length });
    cursor = start + data.length;
  }
  const dataBuf = Buffer.concat(parts);
  const dataStart = align;
  void dataStart;

  // hash 表
  const hash = Buffer.alloc(hashEntries * 16, 0xFF);
  for (const [i, b] of blocks.entries()) {
    let slot = mpq.hashString(b.name, 0) & (hashEntries - 1);
    while (hash.readUInt32LE(slot * 16 + 12) !== 0xFFFFFFFF) slot = (slot + 1) & (hashEntries - 1);
    hash.writeUInt32LE(mpq.hashString(b.name, 1) >>> 0, slot * 16);
    hash.writeUInt32LE(mpq.hashString(b.name, 2) >>> 0, slot * 16 + 4);
    hash.writeUInt16LE(0, slot * 16 + 8);
    hash.writeUInt16LE(0, slot * 16 + 10);
    hash.writeUInt32LE(i >>> 0, slot * 16 + 12);
  }
  // block 表
  const block = Buffer.alloc(blockEntries * 16);
  for (const [i, b] of blocks.entries()) {
    block.writeUInt32LE(b.off >>> 0, i * 16);
    block.writeUInt32LE(b.size, i * 16 + 4);
    block.writeUInt32LE(b.size, i * 16 + 8);
    block.writeUInt32LE((0x80000000 | 0x01000000) >>> 0, i * 16 + 12);
  }

  // 文件 = header + dataBuf(+对齐间隙) + hashEnc + blockEnc
  const hashPos = headerSize + dataBuf.length;
  const hashEnc = mpq.encrypt(hash, mpq.HASH_TABLE_KEY);
  const blockPos = hashPos + hashEnc.length;
  const blockEnc = mpq.encrypt(block, mpq.BLOCK_TABLE_KEY);
  const total = blockPos + blockEnc.length;

  const header = Buffer.alloc(headerSize);
  header.write('MPQ\x1A', 0, 'latin1');
  header.writeUInt32LE(headerSize, 4);
  header.writeUInt32LE(total >>> 0, 8);
  header.writeUInt16LE(0, 12);          // formatVersion
  header.writeUInt16LE(3, 14);          // blockSizeShift → sector 4096
  header.writeUInt32LE(hashPos >>> 0, 16);
  header.writeUInt32LE(blockPos >>> 0, 20);
  header.writeUInt32LE(hashEntries, 24);
  header.writeUInt32LE(blockEntries, 28);

  return Buffer.concat([header, dataBuf, hashEnc, blockEnc]);
}

function writeFixture(base, files) {
  const file = path.join(base, 'test.mpq');
  fs.writeFileSync(file, buildMpq(files));
  return file;
}

test('compactArchive 回收空洞且条目内容逐字节不变', () => {
  const base = fs.mkdtempSync(path.join(os.tmpdir(), 'coa-mpq-compact-'));
  try {
    const A = Buffer.from('AAAA'.repeat(4000));   // ~16KB
    const B = Buffer.from('BBBB'.repeat(3000));   // ~12KB
    const C = Buffer.from('CCCC'.repeat(2000));   // ~8KB
    const file = writeFixture(base, [
      { name: 'a.txt', content: A },
      { name: 'b.txt', content: B },
      { name: 'c.txt', content: C },
    ]);
    const size0 = fs.statSync(file).size;

    // 反复替换 a.txt，制造“旧数据留着”的空洞（真正的注入只追加不回收）
    for (let i = 0; i < 6; i++) {
      const out = mpq.injectMany(file, [{ arcName: 'a.txt', content: Buffer.from(`A${i}`.repeat(3500)) }], { compress: false, allowCreate: true });
      assert.equal(out.ok, true);
    }
    const sizeFrag = fs.statSync(file).size;
    assert.ok(sizeFrag > size0 * 2, `多次注入后体积应显著变大（${size0} → ${sizeFrag}）`);

    const frag = mpq.archiveFragmentation(file);
    assert.ok(frag.holes > 0, `应检测到空洞（实测 ${frag.holes}）`);

    const res = mpq.compactArchive(file);
    assert.equal(res.ok, true, `压紧应成功：${JSON.stringify(res)}`);
    assert.ok(res.after < sizeFrag, `压紧后必须变小（${res.after} < ${sizeFrag}）`);
    assert.ok(res.saved > frag.holes * 0.5, `回收量应接近空洞量（回收 ${res.saved}，空洞 ${frag.holes}）`);

    // 压紧后：三个条目都能按名字读到，内容与“最后一次写入的版本”一致
    const lastA = Buffer.from('A5'.repeat(3500));
    assert.equal(sha1(mpq.readEntry(file, 'a.txt')), sha1(lastA), 'a.txt 内容必须不变');
    assert.equal(sha1(mpq.readEntry(file, 'b.txt')), sha1(B), 'b.txt 内容必须不变');
    assert.equal(sha1(mpq.readEntry(file, 'c.txt')), sha1(C), 'c.txt 内容必须不变');

    // 再压紧一次应无收益（幂等：已经没空洞了）
    const res2 = mpq.compactArchive(file);
    assert.equal(res2.ok, true);
    assert.equal(res2.saved, 0, '已紧凑的归档二次压紧不应再省空间');
  } finally {
    fs.rmSync(base, { recursive: true, force: true });
  }
});

test('compactArchive 保留压缩块原样（不解压不重压）', () => {
  const base = fs.mkdtempSync(path.join(os.tmpdir(), 'coa-mpq-compress-'));
  try {
    const big = Buffer.from('hello world '.repeat(20000)); // 可压缩
    const file = writeFixture(base, [{ name: 'big.txt', content: big }]);
    //By leewheel 2026年12月9日 【同内容不替换】改这里的前提：以前靠"同内容再注入一次"来制造压缩块，
    // 现在 injectMany 会先比对、内容相同就原样跳过（这是老大 2026-12-09 定的规则，也是卡死的解法），
    // 再注入同一份内容根本不会写盘、更不会产生压缩块。所以要压缩块必须注入**内容真的不同**的新内容。
    // 本用例要验的是 compactArchive 的行为，与被注入内容是什么无关，因此造一份新的可压缩内容即可。
    const big2 = Buffer.from('hello world! '.repeat(20000)); // 与 big 不同，但仍高度可压缩
    mpq.injectMany(file, [{ arcName: 'big.txt', content: big2 }], { compress: true, allowCreate: true });
    const rawBefore = fs.readFileSync(file);
    const infoBefore = mpq.entryInfo(file, 'big.txt');
    assert.ok(infoBefore.archived < big2.length, '前提：压缩后应比原文小');

    const res = mpq.compactArchive(file);
    assert.equal(res.ok, true);

    const infoAfter = mpq.entryInfo(file, 'big.txt');
    assert.equal(infoAfter.archived, infoBefore.archived, '压缩块长度必须原样保留');
    assert.equal(infoAfter.flags, infoBefore.flags, '块标志必须原样保留');
    assert.equal(sha1(mpq.readEntry(file, 'big.txt')), sha1(big2), '解压内容必须不变');
    void rawBefore;
  } finally {
    fs.rmSync(base, { recursive: true, force: true });
  }
});

test('archiveFragmentation 对紧凑归档报告零空洞', () => {
  const base = fs.mkdtempSync(path.join(os.tmpdir(), 'coa-mpq-frag-'));
  try {
    const file = writeFixture(base, [
      { name: 'x.txt', content: Buffer.from('x'.repeat(5000)) },
      { name: 'y.txt', content: Buffer.from('y'.repeat(5000)) },
    ]);
    const frag = mpq.archiveFragmentation(file);
    assert.ok(frag.holes < 4096, `全新构造的归档应基本无空洞（实测 ${frag.holes}）`);
  } finally {
    fs.rmSync(base, { recursive: true, force: true });
  }
});

test('真实归档副本压紧后每个 listfile 条目内容不变（只读校验）', t => {
  const sample = 'G:\\COA-RECHECK-PACK\\COA-PUBLISH-REPACK\\Client\\Data\\patch-ZZM.mpq';
  if (!fs.existsSync(sample)) return t.skip('缺少样本归档');
  const base = fs.mkdtempSync(path.join(os.tmpdir(), 'coa-mpq-real-'));
  try {
    const copy = path.join(base, 'zzm.mpq');
    fs.copyFileSync(sample, copy);

    const names = mpq.entryList(copy) || [];
    assert.ok(names.length > 100, '样本应带 (listfile)');
    const before = new Map(names.map(n => [n, sha1(mpq.readEntry(copy, n))]));
    const sizeBefore = fs.statSync(copy).size;

    const res = mpq.compactArchive(copy);
    assert.equal(res.ok, true, `压紧应成功：${JSON.stringify(res)}`);
    assert.ok(res.after < sizeBefore, '压紧后必须变小');

    let bad = 0;
    for (const [n, h] of before) {
      if (sha1(mpq.readEntry(copy, n)) !== h) bad++;
    }
    assert.equal(bad, 0, `压紧后所有条目内容必须不变（变化 ${bad} 个）`);
  } finally {
    fs.rmSync(base, { recursive: true, force: true });
  }
});
