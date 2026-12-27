'use strict';
//By leewheel 20261204 DBC 双发布端到端验证（老大 2026-12-04 明确要求确认）：
//  ① 全量扫描更新包内的 dbc（按档名子目录 / 平铺 / 多层嵌套都要认）
//  ② 全部拷到服务端 <DataDir>\dbc\<表名>.dbc（平铺，不递归子目录）
//  ③ 按包指定档注入 MPQ；没指定就自动落到 patch-ZZN.mpq；档里原本没有该表要能新建条目
const test = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const fsp = require('node:fs/promises');
const os = require('node:os');
const path = require('node:path');
const crypto = require('node:crypto');
const { applyDbcTree } = require('../src/release-update.cjs');
const mpq = require('../src/mpq-inject.cjs');

const md5 = file => crypto.createHash('md5').update(fs.readFileSync(file)).digest('hex');
const CHS = 'G:\\WOW-COA\\Client\\Game\\CoA Client chs\\Data';
const SRC = 'G:\\WOW-COA\\Document\\update-packages\\2026.12.04\\Pre_Update\\client\\data\\dbc\\patch-ZZN.mpq';

function hasSample() {
  return fs.existsSync(path.join(CHS, 'patch-ZZN.mpq')) && fs.existsSync(path.join(SRC, 'Vehicle.dbc'));
}

// 造一个「发布版 flat 布局」的客户端 + 服务端
async function makeWorld(base) {
  const clientRoot = path.join(base, 'Client');
  const serverRoot = path.join(base, 'Server');
  await fsp.mkdir(path.join(clientRoot, 'Data'), { recursive: true });
  await fsp.mkdir(path.join(serverRoot, 'configs'), { recursive: true });
  // flat 布局靠根目录的 worldserver.exe 判定，DataDir 从 conf 读
  await fsp.writeFile(path.join(serverRoot, 'worldserver.exe'), 'stub');
  await fsp.writeFile(path.join(serverRoot, 'configs', 'worldserver.conf'), 'DataDir = "ClientData"\n');
  for (const a of ['patch-ZZN.mpq', 'patch-M.MPQ']) {
    await fsp.copyFile(path.join(CHS, a), path.join(clientRoot, 'Data', a));
  }
  return { clientRoot, serverRoot };
}

test('全量扫描：按档名子目录 / 平铺 / 多层嵌套都认，且两边同时落地', async t => {
  if (!hasSample()) return t.skip('缺少样本客户端');
  const base = fs.mkdtempSync(path.join(os.tmpdir(), 'coa-dbc-scan-'));
  try {
    const { clientRoot, serverRoot } = await makeWorld(base);
    const dbcRoot = path.join(base, 'pkg', 'dbc');
    // 三种布局混放
    const layouts = [
      ['patch-M.MPQ/Vehicle.dbc', 'Vehicle.dbc'],
      ['flat/TransportAnimation.dbc', 'TransportAnimation.dbc'],
      ['deep/a/b/VehicleSeat.dbc', 'VehicleSeat.dbc'],
    ];
    for (const [rel, src] of layouts) {
      const dst = path.join(dbcRoot, rel);
      await fsp.mkdir(path.dirname(dst), { recursive: true });
      await fsp.copyFile(path.join(SRC, src), dst);
    }

    const lines = [];
    const warnings = [];
    const res = await applyDbcTree({ clientRoot, serverRoot, dbcRoot, map: null, onLine: l => lines.push(l), warnings });

    assert.equal(res.length, 3, '三张表都必须被扫到并处理');
    // ② 服务端全部平铺落地，字节一致
    for (const [, table] of layouts) {
      const p = path.join(serverRoot, 'ClientData', 'dbc', table);
      assert.ok(fs.existsSync(p), `服务端必须平铺落地 ${table}`);
      assert.equal(md5(p), md5(path.join(dbcRoot, layouts.find(x => x[1] === table)[0])), `${table} 服务端副本必须与包内一致`);
    }
    // ③ 按包指定档：Vehicle 指定 patch-M.MPQ 就该进 patch-M
    const inM = mpq.readEntry(path.join(clientRoot, 'Data', 'patch-M.MPQ'), 'DBFilesClient\\Vehicle.dbc');
    assert.ok(inM, '按包指定档时，Vehicle 应注入 patch-M.MPQ');
    const srcVehicle = fs.readFileSync(path.join(dbcRoot, 'patch-M.MPQ', 'Vehicle.dbc'));
    assert.equal(crypto.createHash('md5').update(inM).digest('hex'),
      crypto.createHash('md5').update(srcVehicle).digest('hex'), 'patch-M 内 Vehicle 内容必须与包内一致');

    // 未指定档的表应自动落 ZZN
    for (const table of ['TransportAnimation.dbc', 'VehicleSeat.dbc']) {
      const inZzn = mpq.readEntry(path.join(clientRoot, 'Data', 'patch-ZZN.mpq'), 'DBFilesClient\\' + table);
      assert.ok(inZzn, `未指定档的 ${table} 应自动注入 patch-ZZN.mpq`);
    }
  } finally {
    await fsp.rm(base, { recursive: true, force: true });
  }
});

test('档里原本没有该表时能新建条目（新表不能丢）', async t => {
  if (!hasSample()) return t.skip('缺少样本客户端');
  const base = fs.mkdtempSync(path.join(os.tmpdir(), 'coa-dbc-new-'));
  try {
    const { clientRoot, serverRoot } = await makeWorld(base);
    const dbcRoot = path.join(base, 'pkg', 'dbc', 'patch-ZZN.mpq');
    await fsp.mkdir(dbcRoot, { recursive: true });
    // ChrClasses.dbc 原本不在 patch-ZZN 里
    await fsp.copyFile('G:\\WOW-COA\\Document\\update-packages\\2026.12.04\\Pre_Update\\client\\data\\dbc\\ChrClasses.dbc',
      path.join(dbcRoot, 'ChrClasses.dbc'));

    const zzn = path.join(clientRoot, 'Data', 'patch-ZZN.mpq');
    assert.equal(mpq.readEntry(zzn, 'DBFilesClient\\ChrClasses.dbc'), null, '前提：原档里不该有这张表');

    const lines = [];
    await applyDbcTree({ clientRoot, serverRoot, dbcRoot, map: null, onLine: l => lines.push(l), warnings: [] });

    assert.ok(mpq.readEntry(zzn, 'DBFilesClient\\ChrClasses.dbc'), '新表必须能新建条目注入 ZZN');
    const srv = path.join(serverRoot, 'ClientData', 'dbc', 'ChrClasses.dbc');
    assert.ok(fs.existsSync(srv), '新表也必须落服务端');
    assert.equal(md5(srv), md5(path.join(dbcRoot, 'ChrClasses.dbc')) , '服务端副本字节必须一致');
  } finally {
    await fsp.rm(base, { recursive: true, force: true });
  }
});

test('服务端拷的是包内那份，不是客户端旧版（防“服务端留旧表”）', async t => {
  if (!hasSample()) return t.skip('缺少样本客户端');
  const base = fs.mkdtempSync(path.join(os.tmpdir(), 'coa-dbc-srv-'));
  try {
    const { clientRoot, serverRoot } = await makeWorld(base);
    const dbcRoot = path.join(base, 'pkg', 'dbc', 'patch-ZZN.mpq');
    await fsp.mkdir(dbcRoot, { recursive: true });
    await fsp.copyFile(path.join(SRC, 'VanityCollection.dbc'), path.join(dbcRoot, 'VanityCollection.dbc'));

    // 先在服务端放一份“旧表”，内容故意不同（截断版）
    const oldPath = path.join(serverRoot, 'ClientData', 'dbc', 'VanityCollection.dbc');
    await fsp.mkdir(path.dirname(oldPath), { recursive: true });
    const srcBuf = fs.readFileSync(path.join(dbcRoot, 'VanityCollection.dbc'));
    await fsp.writeFile(oldPath, srcBuf.subarray(0, 1000));
    const oldSize = fs.statSync(oldPath).size;

    await applyDbcTree({ clientRoot, serverRoot, dbcRoot, map: null, onLine: () => {}, warnings: [] });

    assert.equal(fs.statSync(oldPath).size, srcBuf.length, '服务端旧表必须被包内新表覆盖');
    assert.equal(md5(oldPath), crypto.createHash('md5').update(srcBuf).digest('hex'),
      '覆盖后内容必须与包内完全一致');
    assert.ok(oldSize < srcBuf.length, '前提：旧表确实比包内小');
  } finally {
    await fsp.rm(base, { recursive: true, force: true });
  }
});
