'use strict';
//By leewheel 20261212 MPQ 体检/修复的回归测试（老大实弹：G:\WOW-COA\patch-B.MPQ）
// 背景：启动器「检查」页对坏档给了「修复」按钮，点下去却什么都不做还弹「已修复」。
//  根因两处：
//   ① diagnose 的 fixable 要求"档旁有 .listfile.txt"，而真实补丁档旁边从来没有，
//      于是 fixable 恒为 false，repairAll 里一个目标都没有，函数返回"成功"；
//   ② repair 只处理"头部偏移"和"补名字"，dangling（越界索引槽）声明可修却没有任何动作。
// 这里守住的行为：
//   ① 名单里漏登的条目，能靠"名字哈希 + 候选池"把名字定死，修完匿名条目归零、内容一字不改；
//   ② 名字撞不上时不许装成功，必须回 ok:false 并把原因说清楚；
//   ③ 越界索引槽能被重排表修掉。
const test = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const os = require('node:os');
const path = require('node:path');
const mpq = require('../src/mpq-inject.cjs');
const doctor = require('../src/mpq-doctor.cjs');

// 最小 MPQ（未压缩、单块、表用 Storm 固定 key 加密），够 doctor 解析即可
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

function sandbox(t) {
  const base = fs.mkdtempSync(path.join(os.tmpdir(), 'coa-mpq-doctor-'));
  t.after(() => fs.rmSync(base, { recursive: true, force: true }));
  return base;
}

// 三份文件；complete=false 时 Patch-B.lua 写进去了却没登记进 (listfile) —— 就是 patch-B.MPQ 的病
function brokenArchive(file, { complete = false } = {}) {
  const listed = ['Interface\\FrameXML\\FrameXML.toc', 'Interface\\FrameXML\\MapPin.lua']
    .concat(complete ? ['Interface\\FrameXML\\Patch-B.lua'] : []);
  const files = [
    { name: 'Interface\\FrameXML\\FrameXML.toc', content: Buffer.from('toc\r\n') },
    { name: 'Interface\\FrameXML\\MapPin.lua', content: Buffer.from('--pin\r\n') },
    { name: 'Interface\\FrameXML\\Patch-B.lua', content: Buffer.from('--汉化\r\n') },
    { name: '(listfile)', content: Buffer.from(listed.join('\r\n') + '\r\n') },
  ];
  fs.writeFileSync(file, buildMpq(files));
}

test('补丁档：漏登记名字的条目靠名字哈希定死，修完匿名归零、内容不变', async t => {
  const base = sandbox(t);
  const file = path.join(base, 'patch-B.MPQ');
  brokenArchive(file);

  const before = doctor.diagnose(file);
  assert.equal(before.state, 'bad', '前提：清单缺名字 → 判为坏档');
  assert.equal(before.unnamed, 1, '前提：一个条目没有名字');
  assert.equal(before.fixable, true, 'fixable 必须为真（否则界面上的「修复」是空按钮）');

  const result = await doctor.repair(file, { extraNames: ['Interface\\FrameXML\\Patch-B.lua'] });
  assert.equal(result.ok, true, `应修好：${result.error}`);
  assert.ok(result.actions.some(line => line.includes('补名字')), '应记录补名字动作');

  const after = doctor.diagnose(file);
  assert.equal(after.unnamed, 0, '修完不应再有匿名条目');
  assert.equal(after.state, 'ok');
  assert.equal(String(mpq.readEntry(file, 'Interface\\FrameXML\\Patch-B.lua')), '--汉化\r\n', '条目内容必须一字不改');
});

test('补丁档：名字撞不上时如实报错，不许装作已修好', async t => {
  const base = sandbox(t);
  const file = path.join(base, 'patch-C.MPQ');
  brokenArchive(file);

  const result = await doctor.repair(file, { extraNames: ['完全无关的名字.txt'] });
  assert.equal(result.ok, false, '修不好就必须回 false');
  assert.match(result.error, /没有名字/, `错误要说清原因：${result.error}`);
  assert.equal(doctor.diagnose(file).unnamed, 1, '档应保持原样');
});

test('补丁档：越界索引槽（dangling）能靠重排索引表修掉', async t => {
  const base = sandbox(t);
  const file = path.join(base, 'patch-D.MPQ');
  brokenArchive(file, { complete: true });

  // 造一个指向不存在块的空闲槽：Ladik 会把它当活条目列出来（不能覆盖真条目的槽，那会把名字也一起废掉）
  const archive = mpq.openArchive(file, { writable: true });
  try {
    let free = -1;
    for (let i = 0; i < archive.hashEntries; i++) {
      if (archive.hashTable.readUInt32LE(i * 16 + 12) === 0xFFFFFFFF) { free = i; break; }
    }
    assert.ok(free >= 0, '前提：hash 表里有空闲槽');
    archive.hashTable.writeUInt32LE(0x11111111, free * 16);
    archive.hashTable.writeUInt32LE(0x22222222, free * 16 + 4);
    archive.hashTable.writeUInt32LE(999, free * 16 + 12);
    const raw = mpq.encrypt(archive.hashTable, mpq.HASH_TABLE_KEY);
    fs.writeSync(archive.fd, raw, 0, raw.length, archive.hashPos);
    fs.fsyncSync(archive.fd);
  } finally {
    mpq.closeArchive(archive);
  }
  const before = doctor.diagnose(file);
  assert.equal(before.dangling, 1, '前提：一个越界槽');
  assert.equal(before.fixable, true);

  const result = await doctor.repair(file);
  assert.equal(result.ok, true, `应修好：${result.error}`);
  assert.equal(doctor.diagnose(file).dangling, 0, '修完不应再有越界槽');
});

test('repairAll：没有可修目标时 fixable=0，让上层如实报错而不是弹「已修复」', async t => {
  const base = sandbox(t);
  const file = path.join(base, 'good.MPQ');
  brokenArchive(file, { complete: true });
  const result = await doctor.repairAll(base, {});
  assert.equal(result.fixable, 0, '好档不该被当成可修目标');
  assert.equal(result.results.length, 0);
});
