'use strict';
//By leewheel 2026年12月9日
// Mapblp 是老大汉化地图时建的 BLP 工具/素材工作区（BlpShell.cs、_清单.tsv、注册BLP查看与预览.ps1…），
// 客户端本体根本不读它：Ascension.exe 与 Extensions.dll 里 "Mapblp" 出现 0 次。
// 但 repack 的 Client 是从 chs 整体拷贝来的，把它一起带进了发布包；启动器又把它当客户端目录，
// 于是一边往玩家目录里复制几千个工具文件，一边逐个核对 —— 2026-12-09 玩家更新就卡在
// 「文件落地核对没通过（共 101 处）：Client\Mapblp\Interface\WorldMap\AzjolNerub\…目标位置没有这个文件」。
// 这三处判定都不许再把它算进去，用测试锁住，防止以后有人「顺手加回来」。
const fs = require('node:fs');
const path = require('node:path');
const assert = require('node:assert');
const test = require('node:test');

const src = name => fs.readFileSync(path.join(__dirname, '..', 'src', name), 'utf8');

test('Mapblp 不被当作客户端文件复制（applyUpdate 的 copyTree skip）', () => {
  const code = src('release-update.cjs');
  assert.match(code, /skip:\s*rel\s*=>\s*\/\^data\\\/mpq\(\\\/\|\$\)\/i\.test\(rel\)\s*\|\|\s*\/\^mapblp\(\\\/\|\$\)\/i\.test\(rel\)/,
    '客户端整树复制必须显式跳过 mapblp');
});

test('Mapblp 不参与文件落地核对（verifyInstalled 的 Client skip）', () => {
  const code = src('release-update.cjs');
  assert.match(code, /\/\^data\\\/\(mpq\|dbc\)\(\\\/\|\$\)\/i\.test\(rel\)\s*\|\|\s*\/\^mapblp\(\\\/\|\$\)\/i\.test\(rel\)/,
    '核对清单必须同样跳过 mapblp，否则包里残留时又报“目标位置没有这个文件”');
});

test('首次归位不把 Mapblp 当客户端目录', () => {
  const code = src('layout-fix.cjs');
  // 只检查 CLIENT_DIRS 这一行（注释里提到 Mapblp 是解释原因，不算漏网）
  const line = code.split('\n').find(text => /const CLIENT_DIRS\s*=/.test(text));
  assert.ok(line, '找不到 CLIENT_DIRS 定义');
  assert.doesNotMatch(line, /Mapblp/, 'CLIENT_DIRS 里不该再有 Mapblp');
});
