'use strict';
//By leewheel 20261213 回归：清客户端缓存不能连"物品名缓存"一起删（bug_218）。
// 现场：12-12 更新后整页幻化收藏显示 Unknown Item，但点「应用」能成功 —— 客户端只是不知道物品叫什么。
// 病根：clearCache 原来 rm -rf 整个 Cache，itemnamecache.wdb 没了，收藏界面几万个物品同时重查，
// 队列被塞满，末端的行直接渲染成 Unknown Item。
const test = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const os = require('node:os');
const path = require('node:path');
const tools = require('../src/client-tools.cjs');

function makeGame() {
  const root = fs.mkdtempSync(path.join(os.tmpdir(), 'coa-clear-cache-'));
  const wdb = path.join(root, 'Cache', 'WDB', 'zhCN');
  fs.mkdirSync(wdb, { recursive: true });
  fs.writeFileSync(path.join(wdb, 'itemnamecache.wdb'), 'x'.repeat(4096));
  fs.writeFileSync(path.join(wdb, 'itemtextcache.wdb'), 'y'.repeat(2048));
  fs.writeFileSync(path.join(wdb, 'creaturecache.wdb'), 'z'.repeat(8192));
  fs.writeFileSync(path.join(root, 'Cache', 'SMT'), 'm'.repeat(1024));
  return root;
}

test('清缓存后物品名与物品描述缓存还在，其它缓存与文件照删', async () => {
  const root = makeGame();
  try {
    const result = await tools.clearCache(root);
    const wdb = path.join(root, 'Cache', 'WDB', 'zhCN');
    assert.equal(fs.existsSync(path.join(wdb, 'itemnamecache.wdb')), true, '物品名缓存必须保留');
    assert.equal(fs.existsSync(path.join(wdb, 'itemtextcache.wdb')), true, '物品描述缓存必须保留');
    assert.equal(fs.existsSync(path.join(wdb, 'creaturecache.wdb')), false, '生物缓存照删');
    assert.equal(fs.existsSync(path.join(root, 'Cache', 'SMT')), false, '其它缓存照删');
    assert.equal(result.kept, 2, '要如实报告留下了几份');
    // 释放量按"实际删掉的字节"算，不能把留下来的也算进去
    assert.equal(result.freed, 8192 + 1024);
  } finally {
    fs.rmSync(root, { recursive: true, force: true });
  }
});

test('多语言目录都保留，残留的暂存目录不留在游戏根目录', async () => {
  const root = makeGame();
  const en = path.join(root, 'Cache', 'WDB', 'enUS');
  fs.mkdirSync(en, { recursive: true });
  fs.writeFileSync(path.join(en, 'itemnamecache.wdb'), 'e'.repeat(512));
  try {
    const result = await tools.clearCache(root);
    assert.equal(fs.existsSync(path.join(en, 'itemnamecache.wdb')), true);
    assert.equal(fs.existsSync(path.join(root, '.coa-cache-keep')), false, '暂存目录必须清掉');
    assert.equal(result.kept, 3);
  } finally {
    fs.rmSync(root, { recursive: true, force: true });
  }
});

test('没有 Cache 目录时安静返回，不报错', async () => {
  const root = fs.mkdtempSync(path.join(os.tmpdir(), 'coa-clear-none-'));
  try {
    const result = await tools.clearCache(root);
    assert.equal(result.freed, 0);
  } finally {
    fs.rmSync(root, { recursive: true, force: true });
  }
});
