//By leewheel 20261212 StormLib 调用层
// 启动器里所有"写"MPQ 的动作（补清单、重排索引表、整档重写、注入文件）都走这里，
// 由静态链接 StormLib 9.41 的 mpqtool.exe 完成 —— 归档格式、压缩块、hash/block 表、
// (listfile) 维护全交给 Blizzard 格式的事实实现，主进程不再自己拼表、也不再同步跑重活。
//
// 为什么放在子进程：修一个 300 MB 的档要读写几十万扇区，放主进程会把窗口卡成"未响应"；
// 子进程崩了也带不崩启动器。
const { execFile } = require('child_process');
const fs = require('fs');
const path = require('path');

let cached = null;

// 打包后 exe 在 resources/ 下；开发时在 launcher/tools/ 下
function toolPath() {
  if (cached) return cached;
  const candidates = [
    process.resourcesPath ? path.join(process.resourcesPath, 'mpqtool.exe') : null,
    path.join(__dirname, '..', 'tools', 'mpqtool.exe'),
  ].filter(Boolean);
  for (const candidate of candidates) {
    try {
      if (fs.existsSync(candidate)) { cached = candidate; return candidate; }
    } catch { /* 下一个候选 */ }
  }
  return null;
}

function available() {
  return !!toolPath();
}

// mpqtool 每个命令都往 stdout 打一行 JSON；退出码非 0 时 stdout 里也有 error 字段
function run(args, { timeout = 0 } = {}) {
  const exe = toolPath();
  if (!exe) return Promise.reject(new Error('缺少 mpqtool.exe（StormLib 组件），无法执行 MPQ 操作'));

  return new Promise((resolve, reject) => {
    execFile(exe, args, { timeout, windowsHide: true, maxBuffer: 32 * 1024 * 1024 }, (error, stdout, stderr) => {
      let data = null;
      const text = String(stdout || '').trim();
      if (text) {
        const last = text.split('\n').pop();
        try { data = JSON.parse(last); } catch { data = null; }
      }
      if (data) {
        if (data.ok === false) return reject(new Error(data.error || 'mpqtool 执行失败'));
        return resolve(data);
      }
      if (error) return reject(new Error(String(stderr || error.message).trim() || 'mpqtool 执行失败'));
      return reject(new Error('mpqtool 没有返回结果'));
    });
  });
}

// 档级概要（StormLib 读，只读）
function info(file) {
  return run(['info', file]);
}

// 逐条可读性校验；deep 时连数据一起读一遍
function verify(file, { deep = false } = {}) {
  return run(deep ? ['verify', file, '--deep'] : ['verify', file]);
}

// 导出单个条目
function readEntry(file, name, outPath) {
  return run(['read', file, name, outPath]);
}

// 补"有块没名字"的历史遗留条目：候选清单里能真实打开的名字才登记
function rescue(file, namesFile, { backup = false } = {}) {
  return run(backup ? ['rescue', file, namesFile, '--backup'] : ['rescue', file, namesFile]);
}

// 只修头部高位块表偏移（只改 8 字节，不碰任何条目内容）——坏档救援用
function repairHeader(file, { backup = false } = {}) {
  return run(backup ? ['repair-header', file, '--backup'] : ['repair-header', file]);
}

// 整档重写（StormLib compact）：去碎片、归一化压缩块、重建两张表与清单
function compact(file, { backup = false } = {}) {
  return run(backup ? ['compact', file, '--backup'] : ['compact', file]);
}

// 注入单个文件
function add(file, diskPath, archivedName, { raw = false, backup = false } = {}) {
  const args = ['add', file, diskPath, archivedName];
  if (raw) args.push('--raw');
  if (backup) args.push('--backup');
  return run(args);
}

// 注入整个目录，档内路径 = 前缀 + 相对路径
function addDir(file, diskDir, prefix, { raw = false, backup = false } = {}) {
  const args = ['adddir', file, diskDir];
  if (prefix) args.push(prefix);
  if (raw) args.push('--raw');
  if (backup) args.push('--backup');
  return run(args);
}

module.exports = { available, toolPath, run, info, verify, readEntry, rescue, repairHeader, compact, add, addDir };
