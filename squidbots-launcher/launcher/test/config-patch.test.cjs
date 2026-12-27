'use strict';
//By leewheel 2026年12月10日 配置增量补丁的回归测试：已有条目保留玩家值，不被强制覆盖。
//End By leewheel
const test = require('node:test');
const assert = require('node:assert');
const fs = require('node:fs');
const path = require('node:path');
const { tempDir } = require('./helpers.cjs');
const { applyEntries, applyConfigPatch } = require('../src/config-patch.cjs');

test('set 遇到已存在的配置项保留玩家值，不强制写入', () => {
  const text = 'WeatherVibe.Enable = 1\nOther.Value = 5\n';
  const r = applyEntries(text, [{ mode: 'set', key: 'WeatherVibe.Enable', value: '0' }]);
  assert.equal(r.text, text, '玩家调过的值原样保留');
  assert.equal(r.changed.length, 0, '没有实际改动');
});

test('set 遇到缺失的配置项仍按 anchor 插入', () => {
  const text = 'A = 1\nB = 2\n';
  const r = applyEntries(text, [{ mode: 'set', key: 'C', value: '3', anchor: 'B' }]);
  assert.equal(r.text, 'A = 1\nB = 2\nC = 3\n');
  assert.equal(r.changed.length, 1);
});

test('set 显式 force:true 才覆盖已存在项，并保留行内注释', () => {
  const text = 'A = 1 # 玩家注释\n';
  const r = applyEntries(text, [{ mode: 'set', key: 'A', value: '2', force: true }]);
  assert.equal(r.text, 'A = 2 # 玩家注释\n');
  assert.equal(r.changed.length, 1);
});

test('line 模式保持强制替换（版本行必须随包更新，不受保留玩家值影响）', () => {
  const text = '# AiPlayerbot.Version = 3.4.4\n';
  const r = applyEntries(text, [{ mode: 'line', prefix: '# AiPlayerbot.Version =', value: ' 3.4.5' }]);
  assert.equal(r.text, '# AiPlayerbot.Version = 3.4.5\n');
  assert.equal(r.changed.length, 1);
});

test('混合条目：只插入缺失的，已存在的一律不动', () => {
  const text = 'A = 玩家值\nB = 2\n';
  const r = applyEntries(text, [
    { mode: 'set', key: 'A', value: '官方值' },
    { mode: 'set', key: 'C', value: '3', anchor: 'B' },
    { mode: 'set', key: 'B', value: '官方值2' }
  ]);
  assert.equal(r.text, 'A = 玩家值\nB = 2\nC = 3\n');
  assert.deepEqual(r.changed, ['C = 3（新增）']);
});

test('applyConfigPatch 没有实际改动时不写文件、不留 bak', async () => {
  const root = await tempDir();
  const dir = path.join(root, 'Server', 'configs');
  fs.mkdirSync(dir, { recursive: true });
  const target = path.join(dir, 'a.conf');
  fs.writeFileSync(target, 'A = 1\n');
  const patchFile = path.join(root, 'configs.patch.json');
  fs.writeFileSync(patchFile, JSON.stringify({
    files: [{ path: 'Server/configs/a.conf', entries: [{ mode: 'set', key: 'A', value: '2' }] }]
  }));
  const r = await applyConfigPatch(root, patchFile);
  assert.equal(r.applied.length, 0, '没有实际应用任何补丁');
  assert.equal(fs.readFileSync(target, 'utf8'), 'A = 1\n', '文件未被改写');
  assert.equal(fs.readdirSync(dir).filter(n => n.includes('.bak')).length, 0, '不留备份垃圾');
});

test('applyConfigPatch 有缺失项才落盘并留 bak', async () => {
  const root = await tempDir();
  const dir = path.join(root, 'Server', 'configs');
  fs.mkdirSync(dir, { recursive: true });
  const target = path.join(dir, 'a.conf');
  fs.writeFileSync(target, 'A = 玩家值\n');
  const patchFile = path.join(root, 'configs.patch.json');
  fs.writeFileSync(patchFile, JSON.stringify({
    files: [{ path: 'Server/configs/a.conf', entries: [
      { mode: 'set', key: 'A', value: '官方值' },
      { mode: 'set', key: 'B', value: '2', anchor: 'A' }
    ] }]
  }));
  const r = await applyConfigPatch(root, patchFile);
  assert.equal(r.applied.length, 1);
  assert.equal(fs.readFileSync(target, 'utf8'), 'A = 玩家值\nB = 2\n', '玩家值保留，只补缺失项');
  assert.equal(fs.readdirSync(dir).filter(n => n.includes('.bak-')).length, 1, '落盘前留一份 bak');
});
