'use strict';
//By leewheel 2026年12月9日 (listfile) 补登的回归测试。
// 背景：老大实弹 —— patch-ZZM.mpq 更新后 Ladik 编辑器在「根目录」多出两个文件
//   Interface\Cursor\UnableRepeatableQuest2.blp / UnableRepeatableQuest4.blp：
//   它们是本次新注入的条目，但没被登记进 (listfile)，工具枚举不到名字，只能当成无路径文件。
//   修法：新条目必须补登 (listfile)（整份重写，和 MPQ 编辑器同一套方法）。
// 这里守住两道关键行为：
//   ① 补登成功、写回后名字数 = 原有 + 新增（现有名单一字不丢）；
//   ② 安全门不能被 MPQ 保留条目 (attributes) 误伤 —— 它本来就不写进 (listfile)，
//      旧实现却把它也算进「必须覆盖」，于是一份完整名单也被判成残缺而拒写。
const test = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const os = require('node:os');
const path = require('node:path');
const mpq = require('../src/mpq-inject.cjs');

// 从零构造最小 MPQ（未压缩、单块、不加密；表用 Storm 固定 key 加密）。
function buildMpq(files) {
  const headerSize = 32;
  const align = 512;
  let hashEntries = 4;
  while (hashEntries < files.length * 2) hashEntries *= 2;
  const blockEntries = files.length;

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
  const block = Buffer.alloc(blockEntries * 16);
  for (const [i, b] of blocks.entries()) {
    block.writeUInt32LE(b.off >>> 0, i * 16);
    block.writeUInt32LE(b.size, i * 16 + 4);
    block.writeUInt32LE(b.size, i * 16 + 8);
    block.writeUInt32LE((0x80000000 | 0x01000000) >>> 0, i * 16 + 12);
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
  return Buffer.concat([header, dataBuf, hashEnc, blockEnc]);
}

// 统计「有哈希槽但没有名字」的条目（Ladik 会显示在根目录的那种）
function anonymousCount(file) {
  const a = mpq.openArchive(file);
  const names = mpq.entryList(file) || [];
  const named = new Set();
  for (const nm of names) { const s = mpq.findSlot(a, nm); if (s.blockIndex >= 0 && s.blockIndex !== 0xFFFFFFFF) named.add(s.blockIndex); }
  const reserved = new Set();
  for (const sp of ['(listfile)', '(attributes)', '(signature)', '(user data)', '(patch_metadata)']) { const s = mpq.findSlot(a, sp); if (s.blockIndex >= 0 && s.blockIndex !== 0xFFFFFFFF) reserved.add(s.blockIndex); }
  let anon = 0;
  for (let i = 0; i < a.hashEntries; i++) {
    const b = a.hashTable.readUInt32LE(i * 16 + 12);
    if (b !== 0xFFFFFFFF && b < a.blockEntries && !named.has(b) && !reserved.has(b)) anon++;
  }
  mpq.closeArchive(a);
  return anon;
}

test('appendToListfile 补登新条目：原有名单一字不丢，新增进名单，匿名块归零', () => {
  const base = fs.mkdtempSync(path.join(os.tmpdir(), 'coa-mpq-listfile-'));
  try {
    const file = path.join(base, 'test.mpq');
    // 三份文件；只有 a、b 登记在 (listfile)，c 是“新注入但漏登”的那种
    fs.writeFileSync(file, buildMpq([
      { name: 'a.txt', content: Buffer.from('A'.repeat(100)) },
      { name: 'b.txt', content: Buffer.from('B'.repeat(100)) },
      { name: 'c.txt', content: Buffer.from('C'.repeat(100)) },
      { name: '(listfile)', content: Buffer.from('a.txt\r\nb.txt\r\n') },
    ]));
    assert.equal(mpq.entryList(file).length, 2, '前提：名单只有 a、b');
    assert.equal(anonymousCount(file), 1, '前提：c 是无名条目');

    const r = mpq.appendToListfile(file, ['c.txt']);
    assert.equal(r.ok, true, `补登应成功：${JSON.stringify(r)}`);
    assert.equal(r.added, 1);
    assert.equal(r.total, 3, '写回后名单应为 原有 2 + 新增 1 = 3');

    const names = mpq.entryList(file).map(n => n.toLowerCase());
    assert.deepEqual([...names].sort(), ['a.txt', 'b.txt', 'c.txt']);
    assert.equal(anonymousCount(file), 0, '补登后不应再有匿名条目');
  } finally {
    fs.rmSync(base, { recursive: true, force: true });
  }
});

test('安全门不被 (attributes) 保留条目误伤：完整名单 + 新增应写入成功', () => {
  const base = fs.mkdtempSync(path.join(os.tmpdir(), 'coa-mpq-listfile-attr-'));
  try {
    const file = path.join(base, 'test.mpq');
    // 关键：档里有 (attributes)（storm 保留条目），它不该算进“必须被名单覆盖”的集合。
    fs.writeFileSync(file, buildMpq([
      { name: 'a.txt', content: Buffer.from('A'.repeat(100)) },
      { name: 'b.txt', content: Buffer.from('B'.repeat(100)) },
      { name: 'c.txt', content: Buffer.from('C'.repeat(100)) },
      { name: '(listfile)', content: Buffer.from('a.txt\r\nb.txt\r\n') },
      { name: '(attributes)', content: Buffer.from([0x01, 0x02, 0x03, 0x04]) },
    ]));

    const r = mpq.appendToListfile(file, ['c.txt']);
    assert.equal(r.ok, true, `含 (attributes) 时补登也应成功（旧实现会误判为“残缺索引”而拒写）：${JSON.stringify(r)}`);
    assert.equal(r.added, 1);
    assert.equal(r.total, 3);
    assert.equal(anonymousCount(file), 0);
  } finally {
    fs.rmSync(base, { recursive: true, force: true });
  }
});
