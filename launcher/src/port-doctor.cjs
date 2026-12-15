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
//By leewheel 20261212 判「端口后面是不是自己人」要读进程路径，和 server-control / proc-table 用同一份实现
const { exePaths } = require('./proc-table.cjs');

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
//By leewheel 20261212 刚关服的瞬间端口还在 TIME_WAIT、系统也来不及完全释放，一次失败就下结论必然误报。
// 隔 200 毫秒重试，三次都失败才算真绑不上。
function bindOnce(port, host) {
  return new Promise(resolve => {
    const server = netSocket.createServer();
    server.once('error', error => resolve({ ok: false, code: error.code || '', message: error.message }));
    server.once('listening', () => server.close(() => resolve({ ok: true, code: '', message: '' })));
    try { server.listen(port, host); } catch (error) { resolve({ ok: false, code: error.code || '', message: error.message }); }
  });
}

async function canBind(port, host = '127.0.0.1', tries = 3) {
  let last = { ok: false, code: '', message: '' };
  for (let attempt = 0; attempt < tries; attempt += 1) {
    last = await bindOnce(port, host);
    if (last.ok) return last;
    if (attempt + 1 < tries) await new Promise(done => setTimeout(done, 200));
  }
  return last;
}

//By leewheel 20261212 谁在监听这个端口（0 = 没人监听）。只读 netstat，不需要管理员。
function listenerPid(port) {
  return new Promise(resolve => {
    execFile('netstat', ['-ano', '-p', 'TCP'], { windowsHide: true }, (error, stdout) => {
      if (error) { resolve(0); return; }
      const needle = new RegExp(`^\\s*TCP\\s+\\S+:${port}\\s+\\S+\\s+LISTENING\\s+(\\d+)\\s*$`, 'i');
      for (const line of String(stdout).split(/\r?\n/)) {
        const found = line.match(needle);
        if (found) { resolve(Number(found[1])); return; }
      }
      resolve(0);
    });
  });
}

//By leewheel 20261212 这个监听进程是不是本整合包自己的程序。判据与 server-control 的 isOurs 同源，取其中两条最稳的：
// 1) .state/<服务>.json 记着同一个 PID 且记录的 exe 在本包目录内（本启动器/管理脚本拉起的）；
// 2) 进程路径落在本包目录内。
// 认不出来一律当外来占用 —— 宁可报真冲突，也不要把别人的程序藏成"正常"。
async function ownsListener(root, pid) {
  if (!root || !pid) return false;
  const base = path.resolve(root).toLowerCase();
  try {
    const dir = path.join(root, '.state');
    for (const name of fs.readdirSync(dir)) {
      if (!name.endsWith('.json')) continue;
      try {
        const record = JSON.parse(fs.readFileSync(path.join(dir, name), 'utf8'));
        if (Number(record?.pid) !== Number(pid)) continue;
        if (String(record?.exe || '').toLowerCase().startsWith(base)) return true;
      } catch { /* 单条坏记录不影响其它服务 */ }
    }
  } catch { /* 没有 .state 目录，继续按进程路径判 */ }
  try {
    const paths = await exePaths([pid]);
    const file = paths.get(pid) || '';
    return !!file && path.resolve(file).toLowerCase().startsWith(base + path.sep);
  } catch { return false; }
}
//End By leewheel

//By leewheel 20261215 占用者的程序路径（只用于说清"是谁"；读不到就留空，绝不因此误报）
async function ownerFile(pid) {
  try {
    const paths = await exePaths([pid]);
    return paths.get(Number(pid)) || '';
  } catch { return ''; }
}
//End By leewheel

//By leewheel 20261212 误报修复（老大反馈「启动器一直误报 3724 被占用」）：
// 老实现只做一次 canBind。登录服正常运行时 3724 被它自己监听着，绑定必然失败，
// 于是每点一次「检查」，检查页都红着说"被系统留走了"，点「修复端口」还会白提一次权。
// 现在先查监听者：是本包自己的程序 → serving（正在正常服务），不算占用；是外来的才算冲突；
// 没人监听才回到 canBind，用来发现"被 Windows 保留段留走"这类真绑不上的情况。
async function diagnose(ports = [3724], { root = '' } = {}) {
  const ranges = await reservedRanges();
  const out = [];
  for (const port of ports) {
    const reserved = reservedFor(ranges, port);
    const pid = await listenerPid(port);
    const row = {
      port,
      reserved: reserved ? `${reserved.start}-${reserved.end}` : '',
      bindable: false,
      code: '',
      blocked: false,
      serving: false,
      pid: pid || 0,
    };
    if (pid) {
      const own = await ownsListener(root, pid);
      row.serving = own;
      row.blocked = !own;
      row.code = own ? '' : 'EADDRINUSE';
      //By leewheel 20261215 bug_228 被「别人」占着时要说清是谁（程序名/路径），
      // 不能只丢一个 EADDRINUSE 让玩家点那个只会重启网络转换服务的「修复端口」白折腾一遍。
      if (!own) row.owner = await ownerFile(pid);
    } else {
      const bind = await canBind(port);
      row.bindable = bind.ok;
      row.blocked = !bind.ok;
      row.code = bind.code;
    }
    out.push(row);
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
//By leewheel 20261212 复查也要带 root：修完如果登录服正好在跑，它自己监听着 3724，
// 不带 root 的复查会把"自家服务在跑"当成"还绑不上"抛错，白让玩家以为没修好。
async function fix({ onLine = () => {}, root = '' } = {}) {
  const dir = fs.mkdtempSync(path.join(os.tmpdir(), 'coa-ports-'));
  const script = elevateScript(dir);
  onLine('需要管理员权限：会调整系统动态端口范围并重启网络地址转换服务（几秒钟）');
  const launched = await runElevated(script);
  const after = path.join(dir, 'coa-ports-after.txt');
  const result = { elevated: launched, after: '', diagnosed: [] };
  if (fs.existsSync(after)) {
    try { result.after = fs.readFileSync(after, 'utf8'); } catch { result.after = ''; }
  }
  result.diagnosed = await diagnose([3724], { root });
  try { fs.rmSync(dir, { recursive: true, force: true }); } catch { /* 清不掉也不影响 */ }
  return result;
}

module.exports = { diagnose, reservedRanges, reservedFor, canBind, listenerPid, ownsListener, ownerFile, fix };
