'use strict';
//By leewheel 20261206 老大 2026-12-06 定案的 DBC 唯一落点规则：
//  ① 更新包里的 DBC 只允许放在 client\data\mpq\patch-ZZN.mpq\DBFilesClient\<表名>.dbc
//  ② 启动器每注入一条 DBC 到客户端档，必须同时拷一份到 <Server>\<DataDir>\dbc\<表名>.dbc
//  ③ client\data\dbc\ 这个目录已废除，包里出现就必须让更新失败（否则又会回到“两条通道都放 DBC”）
const test = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const fsp = require('node:fs/promises');
const os = require('node:os');
const path = require('node:path');
const { applyUpdate } = require('../src/release-update.cjs');

const CHS = 'G:\\WOW-COA\\Client\\Game\\CoA Client chs\\Data';

function hasSample() {
  return fs.existsSync(path.join(CHS, 'patch-ZZN.mpq'));
}

// 造「发布版 flat 布局」：Server 根有 worldserver.exe，DataDir = ClientData
async function makeWorld(base) {
  const clientRoot = path.join(base, 'Client');
  const serverRoot = path.join(base, 'Server');
  await fsp.mkdir(path.join(clientRoot, 'Data'), { recursive: true });
  await fsp.mkdir(path.join(serverRoot, 'configs'), { recursive: true });
  await fsp.writeFile(path.join(serverRoot, 'worldserver.exe'), 'stub');
  await fsp.writeFile(path.join(serverRoot, 'configs', 'worldserver.conf'), 'DataDir = "ClientData"\n');
  await fsp.copyFile(path.join(CHS, 'patch-ZZN.mpq'), path.join(clientRoot, 'Data', 'patch-ZZN.mpq'));
  return { clientRoot, serverRoot };
}

// 造一个最小可用的更新包骨架（顶层必须有内容目录，否则会被结构校验拦下）
async function makePackage(base, { withLegacyDbc = false } = {}) {
  const pkg = path.join(base, 'pkg');
  const content = path.join(pkg, 'Content');
  await fsp.mkdir(path.join(content, 'server', 'SQL'), { recursive: true });
  await fsp.mkdir(path.join(content, 'client', 'data', 'mpq', 'patch-ZZN.mpq', 'DBFilesClient'), { recursive: true });
  if (withLegacyDbc) {
    await fsp.mkdir(path.join(content, 'client', 'data', 'dbc'), { recursive: true });
    await fsp.copyFile(path.join(CHS, 'patch-ZZN.mpq'), path.join(content, 'client', 'data', 'dbc', 'placeholder.bin'));
  }
  return { pkg, content };
}

test('mpq 通道里的 DBC 会同时注入客户端档并拷到服务端', async t => {
  if (!hasSample()) return t.skip('缺少样本客户端');
  const base = fs.mkdtempSync(path.join(os.tmpdir(), 'coa-dbc-zzn-'));
  try {
    const { clientRoot, serverRoot } = await makeWorld(base);
    const { content } = await makePackage(base);

    // 从真客户端档里取一张真实的表当样本
    const src = path.join(CHS, 'patch-ZZN.mpq');
    const buf = require('../src/mpq-inject.cjs').readEntry(src, 'DBFilesClient\\Map.dbc');
    assert.ok(buf && buf.length, '样本 Map.dbc 读不出来');
    const table = path.join(content, 'client', 'data', 'mpq', 'patch-ZZN.mpq', 'DBFilesClient', 'Map.dbc');
    await fsp.writeFile(table, buf);

    const lines = [];
    const result = await applyUpdate({
      root: clientRoot,
      world: content,
      serverRoot,
      clientRoot,
      importSqlFiles: false,
      onLine: l => lines.push(l),
    });

    // ① 客户端档里要有这张表
    const after = require('../src/mpq-inject.cjs').readEntry(path.join(clientRoot, 'Data', 'patch-ZZN.mpq'), 'DBFilesClient\\Map.dbc');
    assert.ok(after && after.length === buf.length, '客户端档里的 Map.dbc 没写进去或大小不符');

    // ② 服务端要有平铺副本，且字节一致
    const serverFile = path.join(serverRoot, 'ClientData', 'dbc', 'Map.dbc');
    assert.ok(fs.existsSync(serverFile), '服务端 ClientData\\dbc\\Map.dbc 不存在');
    assert.equal(fs.statSync(serverFile).size, buf.length, '服务端副本大小与源不一致');

    // ③ 结果里要记录到 dbc 清单（更新完成后核对用）
    assert.ok(result.dbc.some(x => x.table === 'Map.dbc'), 'result.dbc 里没有 Map.dbc 的记录');
  } finally {
    fs.rmSync(base, { recursive: true, force: true });
  }
});

test('包里出现已废除的 client\\data\\dbc 目录 → 更新中止', async t => {
  if (!hasSample()) return t.skip('缺少样本客户端');
  const base = fs.mkdtempSync(path.join(os.tmpdir(), 'coa-dbc-legacy-'));
  try {
    const { clientRoot, serverRoot } = await makeWorld(base);
    const { content } = await makePackage(base, { withLegacyDbc: true });
    await assert.rejects(
      () => applyUpdate({ root: clientRoot, world: content, serverRoot, clientRoot, importSqlFiles: false, onLine: () => {} }),
      /已废弃的 DBC 目录/,
      '旧 dbc 目录存在时没有中止更新',
    );
  } finally {
    fs.rmSync(base, { recursive: true, force: true });
  }
});
