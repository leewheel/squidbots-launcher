'use strict';
//By leewheel 2026年12月9日 【同内容不替换】回归测试。
// 老大 2026-12-09 定案：「先对文件做核验，MPQ 里面和要注入的分析，不同的再注入，相同的不去替换」。
// 这是更新卡死的真解法：旧实现对每一条都 deflate(level 9) 重压 + 追加写盘，从不比对；
// 真实更新包里绝大多数条目跟客户端现有文件逐字节相同（上次已经注过），等于把几 GB 里
// 上千条几 MB 的内容全部解压重压一遍 —— 主进程同步占死，界面「未响应」。
// 本用例锚定四条不变量：
//   ① 内容相同的条目：归档体积一个字节都不变（证明没写盘）；
//   ② 内容相同的条目：结果带 unchanged 标记，且不算 created/replaced；
//   ③ 内容不同的条目：只有它被重写，其余保持原样，读回内容正确；
//   ④ 一批全是同内容时：不报失败（旧判据会把它当成"一条都没写进去"而中止更新）。
const test = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const os = require('node:os');
const path = require('node:path');
const crypto = require('node:crypto');
const mpq = require('../src/mpq-inject.cjs');

const sha1 = buf => crypto.createHash('sha1').update(buf).digest('hex');

// 从零构造最小 MPQ（未压缩、单块、不加密；表用 Storm 固定 key 加密）。与 mpq-compact 用例一致的造法。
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
    let slot = mpq.hashString(b.name, mpq.HASH_TABLE_OFFSET) & (hashEntries - 1);
    while (hash.readUInt32LE(slot * 16 + 12) !== 0xFFFFFFFF) slot = (slot + 1) & (hashEntries - 1);
    hash.writeUInt32LE(mpq.hashString(b.name, mpq.HASH_NAME_A) >>> 0, slot * 16);
    hash.writeUInt32LE(mpq.hashString(b.name, mpq.HASH_NAME_B) >>> 0, slot * 16 + 4);
    hash.writeUInt16LE(0, slot * 16 + 8);
    hash.writeUInt16LE(0, slot * 16 + 10);
    hash.writeUInt32LE(i >>> 0, slot * 16 + 12);
  }
  const block = Buffer.alloc(blockEntries * 16);
  for (const [i, b] of blocks.entries()) {
    block.writeUInt32LE(b.off >>> 0, i * 16);
    block.writeUInt32LE(b.size, i * 16 + 4);
    block.writeUInt32LE(b.size, i * 16 + 8);
    block.writeUInt32LE(mpq.FLAG_EXISTS >>> 0, i * 16 + 12);
  }
  const hashPos = align + dataBuf.length - (align - headerSize);
  const blockPos = hashPos + hashEntries * 16;
  const total = blockPos + blockEntries * 16;
  const header = Buffer.alloc(headerSize);
  header.write('MPQ\x1a', 0, 'binary');
  header.writeUInt32LE(headerSize, 4);
  header.writeUInt32LE(total, 8);
  header.writeUInt16LE(0, 12);
  header.writeUInt16LE(3, 14);
  header.writeUInt32LE(hashPos, 16);
  header.writeUInt32LE(blockPos, 20);
  header.writeUInt32LE(hashEntries, 24);
  header.writeUInt32LE(blockEntries, 28);
  const hashEnc = mpq.encrypt(hash, mpq.HASH_TABLE_KEY);
  const blockEnc = mpq.encrypt(block, mpq.BLOCK_TABLE_KEY);
  return Buffer.concat([header, Buffer.alloc(align - headerSize), dataBuf.subarray(align - headerSize), hashEnc, blockEnc]);
}

function writeFixture(base, files) {
  const file = path.join(base, 'test.mpq');
  fs.writeFileSync(file, buildMpq(files));
  return file;
}

test('同内容不替换：体积零增长 + unchanged 标记', () => {
  const base = fs.mkdtempSync(path.join(os.tmpdir(), 'coa-mpq-same-'));
  try {
    // 三份内容都足够大，压缩才有意义（小文件压缩收益不明显，断言体积不变才可靠）
    const a = Buffer.from('alpha '.repeat(4000));
    const b = Buffer.from('bravo '.repeat(4000));
    const c = Buffer.from('charlie '.repeat(4000));
    const file = writeFixture(base, [
      { name: 'a.txt', content: a },
      { name: 'b.txt', content: b },
      { name: 'c.txt', content: c },
    ]);
    // 先压缩注入一轮，制造压缩块，体积基线
    const r0 = mpq.injectMany(file, [
      { arcName: 'a.txt', content: a },
      { arcName: 'b.txt', content: b },
      { arcName: 'c.txt', content: c },
    ], { compress: true, allowCreate: true });
    assert.equal(r0.ok, true);
    const sizeBase = fs.statSync(file).size;
    const hashes = { a: sha1(a), b: sha1(b), c: sha1(c) };

    // 第二轮：内容完全相同 → 应该一个字都不写
    const r1 = mpq.injectMany(file, [
      { arcName: 'a.txt', content: a },
      { arcName: 'b.txt', content: b },
      { arcName: 'c.txt', content: c },
    ], { compress: true, allowCreate: true });
    assert.equal(r1.ok, true, '整批同内容必须是成功，不是失败');
    assert.equal(r1.unchangedOnly, true, '整批同内容应走 unchangedOnly 分支');
    const sizeAfterSame = fs.statSync(file).size;
    assert.equal(sizeAfterSame, sizeBase, '① 内容全同 ⇒ 归档体积必须一字节不增');
    for (const one of r1.results) {
      assert.equal(one.ok, true);
      assert.equal(one.unchanged, true, `② ${one.arcName} 应标 unchanged`);
      assert.equal(one.created, false, `② ${one.arcName} 不应标 created`);
    }
    assert.equal(sha1(mpq.readEntry(file, 'a.txt')), hashes.a, '内容仍正确');
    assert.equal(sha1(mpq.readEntry(file, 'b.txt')), hashes.b, '内容仍正确');
    assert.equal(sha1(mpq.readEntry(file, 'c.txt')), hashes.c, '内容仍正确');

    // 第三轮：只改 b → 只有 b 被重写，a/c 仍 unchanged
    const b2 = Buffer.from('bravo2 '.repeat(4000));
    const r2 = mpq.injectMany(file, [
      { arcName: 'a.txt', content: a },
      { arcName: 'b.txt', content: b2 },
      { arcName: 'c.txt', content: c },
    ], { compress: true, allowCreate: true });
    assert.equal(r2.ok, true);
    const bRes = r2.results.find(x => x.arcName === 'b.txt');
    assert.equal(bRes.unchanged, undefined, '③ b.txt 内容变了，必须真的是重写');
    const aRes = r2.results.find(x => x.arcName === 'a.txt');
    const cRes = r2.results.find(x => x.arcName === 'c.txt');
    assert.equal(aRes.unchanged, true, '③ a.txt 内容没变，必须跳过');
    assert.equal(cRes.unchanged, true, '③ c.txt 内容没变，必须跳过');
    assert.equal(sha1(mpq.readEntry(file, 'a.txt')), hashes.a, '③ a.txt 内容保持原样');
    assert.equal(sha1(mpq.readEntry(file, 'c.txt')), hashes.c, '③ c.txt 内容保持原样');
    assert.equal(sha1(mpq.readEntry(file, 'b.txt')), sha1(b2), '③ b.txt 必须是新内容');
    // 体积只该因为 b 被重写而增长，不该是三倍
    const growth = fs.statSync(file).size - sizeBase;
    assert.ok(growth > 0, '③ 有内容变化时体积应增长');
    assert.ok(growth < Buffer.byteLength(b2), '③ 体积增长只应为被改那一条，不该整批重写');
  } finally {
    fs.rmSync(base, { recursive: true, force: true });
  }
});

test('同内容比对对"压缩块"同样成立（读回原文再比，不比压缩字节）', () => {
  const base = fs.mkdtempSync(path.join(os.tmpdir(), 'coa-mpq-same2-'));
  try {
    const content = Buffer.from('compress me please '.repeat(8000));
    const file = writeFixture(base, [{ name: 'x.txt', content: Buffer.from('placeholder') }]);
    mpq.injectMany(file, [{ arcName: 'x.txt', content }], { compress: true, allowCreate: true });
    const info = mpq.entryInfo(file, 'x.txt');
    assert.ok(info.archived < content.length, '前提：确实是压缩存储');
    const size0 = fs.statSync(file).size;

    // 再注入同一份原文：必须判定相同（不能因为"压缩后字节不同"就误判为不同）
    const r = mpq.injectMany(file, [{ arcName: 'x.txt', content }], { compress: true, allowCreate: true });
    assert.equal(r.ok, true);
    assert.equal(r.results[0].unchanged, true, '压缩块也应比对原文后判定相同');
    assert.equal(fs.statSync(file).size, size0, '判定相同就不该写盘');
    assert.equal(sha1(mpq.readEntry(file, 'x.txt')), sha1(content), '内容仍正确');
  } finally {
    fs.rmSync(base, { recursive: true, force: true });
  }
});
