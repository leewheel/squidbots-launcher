'use strict';
//By leewheel 20261204 copyTree 内容相同时跳过拷贝（累积包 800MB+ 每版全量重写盘的问题）
const test = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const fsp = require('node:fs/promises');
const os = require('node:os');
const path = require('node:path');
const { copyTree } = require('../src/release-update.cjs');

function tmp(prefix) {
  return fs.mkdtempSync(path.join(os.tmpdir(), prefix));
}

test('内容相同的文件不被覆盖（mtime 不变），内部记录 skipped', async () => {
  const from = tmp('coa-copy-src-');
  const to = tmp('coa-copy-dst-');
  const body = '一模一样的内容 ' + 'x'.repeat(200);

  await fsp.writeFile(path.join(from, 'same.txt'), body);
  await fsp.writeFile(path.join(to, 'same.txt'), body);
  // 让目标 mtime 明显早于源，便于判断“有没有被重写”
  const old = new Date(Date.now() - 86400000);
  await fsp.utimes(path.join(to, 'same.txt'), old, old);
  const beforeStat = await fsp.stat(path.join(to, 'same.txt'));

  const count = await copyTree(from, to);
  const afterStat = await fsp.stat(path.join(to, 'same.txt'));

  assert.equal(count, 1, 'count 应仍按文件数返回');
  assert.equal(copyTree.lastSkipped, 1, '应记录跳过 1 个');
  assert.equal(afterStat.mtimeMs, beforeStat.mtimeMs, '内容相同就不该重写（mtime 应保持原样）');
});

test('内容不同的文件必须被覆盖', async () => {
  const from = tmp('coa-copy-src2-');
  const to = tmp('coa-copy-dst2-');
  await fsp.writeFile(path.join(from, 'diff.txt'), '新内容');
  await fsp.writeFile(path.join(to, 'diff.txt'), '旧内容');

  const count = await copyTree(from, to);
  assert.equal(count, 1);
  assert.equal(copyTree.lastSkipped, 0, '内容不同不该跳过');
  assert.equal(await fsp.readFile(path.join(to, 'diff.txt'), 'utf8'), '新内容', '必须被覆盖成新内容');
});

test('大小相同但内容不同也必须覆盖（防 md5 判定被 size 短路）', async () => {
  const from = tmp('coa-copy-src3-');
  const to = tmp('coa-copy-dst3-');
  await fsp.writeFile(path.join(from, 'ab.txt'), 'AAAA');
  await fsp.writeFile(path.join(to, 'ab.txt'), 'BBBB');

  const count = await copyTree(from, to);
  assert.equal(copyTree.lastSkipped, 0);
  assert.equal(await fsp.readFile(path.join(to, 'ab.txt'), 'utf8'), 'AAAA');
});

test('目标不存在时必须拷贝', async () => {
  const from = tmp('coa-copy-src4-');
  const to = tmp('coa-copy-dst4-');
  await fsp.writeFile(path.join(from, 'new.txt'), '新文件');

  const count = await copyTree(from, to);
  assert.equal(copyTree.lastSkipped, 0);
  assert.ok(fs.existsSync(path.join(to, 'new.txt')));
  assert.equal(await fsp.readFile(path.join(to, 'new.txt'), 'utf8'), '新文件');
});

test('only 过滤生效：只拷匹配的文件（补的是 1949 行漏传的 only 参数）', async () => {
  const from = tmp('coa-copy-src5-');
  const to = tmp('coa-copy-dst5-');
  await fsp.writeFile(path.join(from, 'patch-ZZM.mpq'), '整档');
  await fsp.writeFile(path.join(from, 'readme.txt'), '不该被拷');
  await fsp.writeFile(path.join(from, 'notes.json'), '不该被拷');

  const count = await copyTree(from, to, { only: /\.mpq$/i });
  assert.equal(count, 1, '只有 .mpq 应该被拷');
  assert.ok(fs.existsSync(path.join(to, 'patch-ZZM.mpq')));
  assert.ok(!fs.existsSync(path.join(to, 'readme.txt')), 'only 过滤掉的文件不能出现');
  assert.ok(!fs.existsSync(path.join(to, 'notes.json')), 'only 过滤掉的文件不能出现');
});

test('skip 与 only 同时生效', async () => {
  const from = tmp('coa-copy-src6-');
  const to = tmp('coa-copy-dst6-');
  await fsp.writeFile(path.join(from, 'a.mpq'), 'x');
  await fsp.writeFile(path.join(from, 'b.mpq'), 'y');

  const count = await copyTree(from, to, {
    only: /\.mpq$/i,
    skip: rel => rel === 'b.mpq',
  });
  assert.equal(count, 1);
  assert.ok(fs.existsSync(path.join(to, 'a.mpq')));
  assert.ok(!fs.existsSync(path.join(to, 'b.mpq')));
});
