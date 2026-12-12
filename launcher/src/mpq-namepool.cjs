'use strict';
//By leewheel 20261212 随启动器发布的「文件名候选池」（resources/name-pool.txt.gz）。
// 用途只有一个：给 mpq-doctor 做名字反查 —— 补丁档里"有块没名字"的条目，名字只剩哈希，
// 本机客户端如果没有任何一处还写着这个路径，就再也反查不出来。池子里放的是历次客户端
// 各补丁档 (listfile) 收集到的全部路径，由 scripts/build-name-pool.cjs 生成、随包发布。
// 加载是惰性的：只有真的要修档时才解压，日常检查完全不碰它。
const fs = require('fs');
const path = require('path');
const zlib = require('zlib');

let cached;
let tried = false;

function poolPath() {
  const candidates = [
    process.resourcesPath ? path.join(process.resourcesPath, 'name-pool.txt.gz') : null,
    path.join(__dirname, '..', 'tools', 'name-pool.txt.gz'),
  ].filter(Boolean);
  for (const candidate of candidates) {
    try { if (fs.existsSync(candidate)) return candidate; } catch { /* 下一个候选 */ }
  }
  return null;
}

// 返回路径数组；没有池子或读不出来时返回空数组（调用方按"没有候选"处理，不报错）
function names() {
  if (tried) return cached;
  tried = true;
  cached = [];
  const file = poolPath();
  if (!file) return cached;
  try {
    const list = zlib.gunzipSync(fs.readFileSync(file)).toString('utf8').split('\n');
    cached = list.map(line => line.trim()).filter(Boolean);
  } catch {
    cached = [];
  }
  return cached;
}

function size() {
  return names().length;
}

module.exports = { poolPath, names, size };
