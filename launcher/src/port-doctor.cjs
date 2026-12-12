'use strict';
// 端口体检与修复：登录服固定绑 3724，一旦被 Windows 的"保留端口"或别的程序占走，
// 启动器只会看到"程序自己报错退出"，日志里是 WSAEACCES（以一种访问权限不允许的方式…）。
// 这里专门把这条拎出来：只读 netsh 就能判断，修复走提权（和 network.cjs 同一套 Start-Process -Verb RunAs）。
// By leewheel 20261212
const { spawn, execFile } = require('child_process');
const fs = require('fs');
const os = require('os');
const path = require('path');
const netSocket = require('net');

// 读系统保留端口区间（不需要管理员）
function reservedRanges() {
  return new Promise(resolve => {
    execFile('netsh', ['int', 'ipv4', 'show', 'excludedportrange', 'protocol=tcp'], { windowsHide: true },
      (error, stdout) => {
        if (error) { resolve([]); return; }
        const rows = [];
        for (const line of String(stdout).split(/\r?\n/)) {
          const m = line.trim().match(/^(\d+)\s+(\d+)(\s+\*)?$/);
          if (m) rows.push({ start: Number(m[1]), end: Number(m[2]) });
        }
        resolve(rows);
      });
  });
}

// 这个端口是不是被系统留走了
function reservedFor(ranges, port) {
  return ranges.find(row => port >= row.start && port <= row.end) || null;
}

// 真的能绑上吗（绑不上就是 WSAEACCES/被占）
function canBind(port, host = '127.0.0.1') {
  return new Promise(resolve => {
    const server = netSocket.createServer();
    server.once('error', error => resolve({ ok: false, code: error.code || '', message: error.message }));
    server.once('listening', () => server.close(() => resolve({ ok: true, code: '', message: '' })));
    try { server.listen(port, host); } catch (error) { resolve({ ok: false, code: error.code || '', message: error.message }); }
  });
}

// 一次问清楚：登录端口能不能用、是被谁挡的
async function diagnose(ports = [3724]) {
  const ranges = await reservedRanges();
  const out = [];
  for (const port of ports) {
    const reserved = reservedFor(ranges, port);
    const bind = await canBind(port);
    out.push({
      port,
      reserved: reserved ? `${reserved.start}-${reserved.end}` : '',
      bindable: bind.ok,
      code: bind.code,
      blocked: !bind.ok,
    });
  }
  return out;
}

// 提权脚本：把动态端口范围挪到 IANA 段（系统以后不会再随机把 3724 留走），再重启 winnat 释放现有保留
function elevateScript(dir) {
  const file = path.join(dir, 'coa-fix-ports.ps1');
  const lines = [
    '$ErrorActionPreference = "Continue"',
    '# 1) 动态端口范围挪到 49152 起（IANA 保留段），系统不会再从 1024-49151 里随机预留',
    'netsh int ipv4 set dynamicport tcp start=49152 num=16384 | Out-Null',
    'netsh int ipv6 set dynamicport tcp start=49152 num=16384 | Out-Null',
    '# 2) 重启 WinNAT，让已经占着的那批保留端口当场释放',
    'net stop winnat | Out-Null',
    'net start winnat | Out-Null',
    '# 3) 复查写进结果文件，启动器读它',
    'netsh int ipv4 show excludedportrange protocol=tcp | Out-File -Encoding utf8 "' + path.join(dir, 'coa-ports-after.txt') + '"',
  ];
  fs.writeFileSync(file, lines.join('\r\n'), 'utf8');
  return file;
}

function runElevated(script) {
  return new Promise(resolve => {
    const inner = `try { Start-Process powershell.exe -Verb RunAs -WindowStyle Hidden -Wait -ArgumentList '-NoProfile','-ExecutionPolicy','Bypass','-File','${script.replace(/'/g, "''")}'; exit 0 } catch { exit 1 }`;
    const child = spawn('powershell.exe', ['-NoProfile', '-Command', inner], { windowsHide: true });
    child.on('error', () => resolve(false));
    child.on('exit', code => resolve(code === 0));
  });
}

// 修：先尝试直接提权重启 winnat；成功后再诊断一次
async function fix({ onLine = () => {} } = {}) {
  const dir = fs.mkdtempSync(path.join(os.tmpdir(), 'coa-ports-'));
  const script = elevateScript(dir);
  onLine('需要管理员权限：会调整系统动态端口范围并重启网络地址转换服务（几秒钟）');
  const launched = await runElevated(script);
  const after = path.join(dir, 'coa-ports-after.txt');
  const result = { elevated: launched, after: '', diagnosed: [] };
  if (fs.existsSync(after)) {
    try { result.after = fs.readFileSync(after, 'utf8'); } catch { result.after = ''; }
  }
  result.diagnosed = await diagnose([3724]);
  try { fs.rmSync(dir, { recursive: true, force: true }); } catch { /* 清不掉也不影响 */ }
  return result;
}

module.exports = { diagnose, reservedRanges, reservedFor, canBind, fix };
