'use strict';
// Who can join the server: this PC only, or other PCs (LAN or Internet).
// The choice is kept in Settings/network.json (a file of ours, which repack updates never ship nor replace)
// and applied to what the repack rewrites at each update: Scripts/manage.py (the realmlist row it resets at
// every start) and the BindIP of both config templates. The launcher applies it again after every update and
// before every start, so the edits are never lost.
const fs = require('node:fs/promises');
const os = require('node:os');
const path = require('node:path');
const { spawn, execFile } = require('node:child_process');
//By leewheel 2026-11-02 布局适配：发布版直接改 configs\*.conf，并用随包的 mysql 客户端写 realmlist 行
const { serverLayout } = require('./layout.cjs');

const FILE = 'Settings/network.json';
const ADDRESS = /^(?=.{1,253}$)[A-Za-z0-9](?:[A-Za-z0-9.-]*[A-Za-z0-9])?$/;
const NAME = /^[\w '().-]{1,32}$/;
const DEFAULT = { mode: 'local', address: '127.0.0.1', name: 'AzerothCore' };

// The choice made in the launcher; without one (chosen: false), what the repack's own files say today, so
// a server opened by hand is shown as it is and never rewritten.
async function readNetwork(root) {
  try {
    const value = JSON.parse(await fs.readFile(path.join(root, FILE), 'utf8'));
    return { mode: value.mode === 'open' ? 'open' : 'local', address: ADDRESS.test(value.address || '') ? value.address : DEFAULT.address, name: NAME.test(value.name || '') ? value.name : DEFAULT.name, chosen: true };
  } catch { return { ...(await currentNetwork(root)), chosen: false }; }
}

async function currentNetwork(root) {
  const read = relative => fs.readFile(path.join(root, ...relative.split('/')), 'utf8').catch(() => '');
  const L = serverLayout(root);
  //By leewheel 2026-11-02 官方整合包读 Settings 模板（启动时会重新生成 conf），发布版直接读 configs 里的 conf
  let bind = /^[ \t]*BindIP[ \t]*=[ \t]*"([^"]*)"/m.exec(await read('Settings/worldserver.conf.template'))?.[1];
  if (bind === undefined) bind = /^[ \t]*BindIP[ \t]*=[ \t]*"([^"]*)"/m.exec(await read(`${L.configs}/worldserver.conf`))?.[1];
  const row = /UPDATE acore_auth\.realmlist SET name='([^']*)',address='([^']*)'/.exec(await read('Scripts/manage.py'));
  const address = ADDRESS.test(row?.[2] || '') ? row[2] : DEFAULT.address;
  const name = NAME.test(row?.[1] || '') ? row[1] : DEFAULT.name;
  return { mode: bind && bind !== '127.0.0.1' ? 'open' : 'local', address, name };
}

// The IPv4 addresses of this PC on its local networks (what other PCs of the house use).
function lanAddresses() {
  return Object.values(os.networkInterfaces()).flat().filter(item => item && item.family === 'IPv4' && !item.internal && !item.address.startsWith('169.254.')).map(item => item.address);
}

// Rewrites the realmlist row of manage.py and the BindIP lines; returns the files it changed.
async function applyNetwork(root, wanted) {
  const network = wanted || await readNetwork(root);
  // Nothing chosen in the launcher: the files stay as the player (or the repack) left them.
  if (!wanted && !network.chosen) return [];
  const open = network.mode === 'open';
  const address = open ? network.address : '127.0.0.1';
  const changed = [];
  const edit = async (relative, change) => {
    const file = path.join(root, relative);
    const text = await fs.readFile(file, 'utf8').catch(() => null);
    if (text === null) return;
    const next = change(text);
    if (next === text) return;
    // Written beside, then renamed: a power cut never leaves half a manage.py or template.
    const temp = `${file}.tmp-${process.pid}`;
    await fs.writeFile(temp, next);
    await fs.rename(temp, file);
    changed.push(relative);
  };
  await edit('Scripts/manage.py', text => text.replace(/(UPDATE acore_auth\.realmlist SET name=')[^']*(',address=')[^']*(')/, (_m, a, b, c) => `${a}${network.name.replace(/'/g, '')}${b}${address}${c}`));
  for (const template of ['Settings/authserver.conf.template', 'Settings/worldserver.conf.template']) {
    await edit(template, text => text.replace(/^([ \t]*BindIP[ \t]*=[ \t]*)"[^"]*"/m, `$1"${open ? '0.0.0.0' : '127.0.0.1'}"`));
  }
  // The remote console (RA, with the repack account) answers this PC only, even on an open server.
  await edit('Settings/worldserver.conf.template', text => text.replace(/^([ \t]*Ra\.IP[ \t]*=[ \t]*)"[^"]*"/m, '$1"127.0.0.1"'));
  //By leewheel 2026-11-02 发布版布局：直接改 configs 下的两份配置，并把 realmlist 行写进数据库
  const layout = serverLayout(root);
  if (layout.kind === 'flat') {
    for (const file of [`${layout.configs}/authserver.conf`, `${layout.configs}/worldserver.conf`]) {
      await edit(file, text => text.replace(/^([ \t]*BindIP[ \t]*=[ \t]*)"[^"]*"/m, `$1"${open ? '0.0.0.0' : '127.0.0.1'}"`));
    }
    await edit(`${layout.configs}/worldserver.conf`, text => text.replace(/^([ \t]*Ra\.IP[ \t]*=[ \t]*)"[^"]*"/m, '$1"127.0.0.1"'));
    await setRealmRow(root, { name: network.name, address }).catch(() => []);
  }
  return changed;
}

// 发布版：realmlist 的第一行（id=1）用随包的 mysql 客户端写；MySQL 没跑时静默跳过（下次启动再写）
function setRealmRow(root, { name, address }) {
  const exe = path.join(root, 'mysql', 'bin', 'mysql.exe');
  const ini = path.join(root, 'mysql', 'admin-client.ini');
  const sql = `UPDATE acore_auth.realmlist SET name='${String(name).replace(/'/g, '')}',address='${String(address).replace(/'/g, '')}' WHERE id = 1`;
  return new Promise(resolve => execFile(exe, [`--defaults-file=${ini}`, '-e', sql], { windowsHide: true, timeout: 20000 }, () => resolve([])));
}

async function saveNetwork(root, value) {
  const network = { mode: value?.mode === 'open' ? 'open' : 'local', address: String(value?.address || '').trim() || DEFAULT.address, name: String(value?.name || '').trim() || DEFAULT.name };
  if (!ADDRESS.test(network.address)) throw new Error('This is not a valid address (an IP like 192.168.1.50, or a name like play.example.org).');
  if (!NAME.test(network.name)) throw new Error('The realm name uses letters, digits, spaces and . - ( ) only (32 at most).');
  await fs.mkdir(path.join(root, 'Settings'), { recursive: true });
  await fs.writeFile(path.join(root, FILE), JSON.stringify(network, null, 2));
  return { network, changed: await applyNetwork(root, network) };
}

// Our programs: the bots worldserver (the realms run it too), the repack's own worldserver and the authserver.
const PROGRAMS = { world: ['CoA-Bots/Core/worldserver.exe', 'Core/worldserver.exe', 'worldserver.exe'], auth: ['Core/authserver.exe', 'authserver.exe'] };
const portList = values => [...new Set(values.map(Number).filter(port => port > 0 && port < 65536))];

// Windows Firewall: one inbound rule for the login and world ports (the realms' too), and our programs allowed on
// those ports only (so Windows never asks again, and the remote console port stays closed). Block rules on our
// programs are removed only when the player asked for it (blocks, from firewallBlocks): Windows makes them when its
// "allow access" window is cancelled, and a block rule wins over every allow rule. Needs the administrator: Windows
// asks the player (UAC); nothing is done without that consent.
function openFirewall(root, ports, { blocks = [] } = {}) {
  const name = `SquidBots ${path.basename(root)}`.replace(/[^\w .-]/g, '');
  const list = portList([ports.auth, ports.world, ...(ports.extra || [])]);
  const worlds = portList([ports.world, ...(ports.extra || [])]);
  const program = (id, exe, open) => [
    `netsh advfirewall firewall delete rule name="${name} ${id}" | Out-Null`,
    ...(open.length && require('node:fs').existsSync(path.join(root, exe)) ? [`netsh advfirewall firewall add rule name="${name} ${id}" dir=in action=allow program="${path.join(root, exe)}" protocol=TCP localport=${open.join(',')}`] : []),
  ];
  const lines = [
    `netsh advfirewall firewall delete rule name="${name} ports" | Out-Null`,
    `netsh advfirewall firewall add rule name="${name} ports" dir=in action=allow protocol=TCP localport=${list.join(',')}`,
    // The program rules of older launchers (every port of the worldservers) are removed.
    ...[0, 1, 2].map(index => `netsh advfirewall firewall delete rule name="${name} program ${index}" | Out-Null`),
    ...PROGRAMS.world.flatMap((exe, index) => program(`world ${index}`, exe, worlds)),
    ...PROGRAMS.auth.flatMap((exe, index) => program(`auth ${index}`, exe, portList([ports.auth]))),
    ...blocks.filter(rule => /^[\w{}-]{1,80}$/.test(rule.name)).map(rule => `Remove-NetFirewallRule -Name '${rule.name}' -ErrorAction SilentlyContinue`),
  ];
  // The commands go in a script file run elevated: no quoting through two shells.
  const script = path.join(os.tmpdir(), `squidbots-firewall-${process.pid}.ps1`);
  return fs.writeFile(script, lines.join('\r\n') + '\r\n').then(() => new Promise((resolve, reject) => {
    const elevate = `try { Start-Process powershell.exe -Verb RunAs -WindowStyle Hidden -Wait -ArgumentList '-NoProfile','-ExecutionPolicy','Bypass','-File','${script.replace(/'/g, "''")}'; exit 0 } catch { exit 1 }`;
    const child = spawn('powershell.exe', ['-NoProfile', '-Command', elevate], { windowsHide: true });
    //By leewheel 20261206 老大看到界面弹出「启动外部程序失败：操作被系统拒绝（EPERM）」，
    // 完全不知道这是在改防火墙、更不知道要授权。原始错误是 spawn 抛的，没有任何上下文，
    // 所以这里统一换成中文原话，把「做什么、需要什么、该怎么办」讲清楚。
    // EPERM/EACCES 的实弹：杀毒软件或安全策略直接拦掉了 powershell.exe 进程创建（走不到 UAC）；
    // 真机上正常情况是弹 UAC，玩家点「是」就好。
    child.once('error', error => {
      fs.unlink(script).catch(() => {});
      if (error && (error.code === 'EPERM' || error.code === 'EACCES')) {
        reject(new Error('无法打开 Windows 防火墙：系统拒绝运行 PowerShell。可能是杀毒软件或安全策略拦住了它；请先放行 PowerShell 后重试，或手动放行端口' + list.join('、')));
        return;
      }
      if (error && error.code === 'ENOENT') {
        reject(new Error('无法打开 Windows 防火墙：系统里找不到 PowerShell。请手动放行端口' + list.join('、')));
        return;
      }
      reject(new Error('无法打开 Windows 防火墙：' + (error?.message || '未知错误')));
    });
    child.once('exit', code => {
      fs.unlink(script).catch(() => {});
      if (code === 0) resolve(true); else reject(new Error('没有修改防火墙：管理员授权被拒绝或取消了。想改的话请再点一次，并在弹窗里选「是」'));
    });
  }));
}
//End By leewheel

// The enabled inbound Block rules on a program of this server, read from the rules Windows keeps in the registry
// (no administrator needed, a fraction of a second; Get-NetFirewallRule takes seconds).
const RULES_KEY = 'HKLM\\SYSTEM\\CurrentControlSet\\Services\\SharedAccess\\Parameters\\FirewallPolicy\\FirewallRules';
function parseBlocks(text, root) {
  const folder = `${path.resolve(root).toLowerCase()}\\`;
  return String(text || '').split(/\r?\n/).map(line => /^\s*(\S+)\s+REG_SZ\s+(.*)$/.exec(line)).filter(Boolean).map(([, name, value]) => {
    const fields = Object.fromEntries(value.split('|').filter(part => part.includes('=')).map(part => [part.slice(0, part.indexOf('=')).toLowerCase(), part.slice(part.indexOf('=') + 1)]));
    return { name, display: fields.name || name, program: fields.app || '', block: /^block$/i.test(fields.action || ''), active: /^true$/i.test(fields.active || ''), inbound: /^in$/i.test(fields.dir || '') };
  }).filter(rule => rule.block && rule.active && rule.inbound && rule.program.toLowerCase().startsWith(folder)).map(({ name, display, program }) => ({ name, display, program }));
}
function firewallBlocks(root) {
  if (process.platform !== 'win32') return Promise.resolve([]);
  return new Promise(resolve => {
    //By leewheel 20261206 读防火墙规则只是「服务器检查」页的一条提示，读不到必须降级成空列表：
    // execFile 在 spawn 阶段失败（权限不足 / 杀软拦截 / 系统缺 reg.exe）是**同步抛错**，
    // 以前没有 try 兜住，一个提示项能把整页检查带崩（2026-12-06 回归测试实弹：spawn EPERM）。
    try {
      require('node:child_process').execFile('reg.exe', ['query', RULES_KEY], { windowsHide: true, timeout: 15000, maxBuffer: 16 * 1024 * 1024 }, (error, out) => resolve(error ? [] : parseBlocks(out, root)));
    } catch {
      resolve([]);
    }
    //End By leewheel
  });
}

module.exports = { readNetwork, saveNetwork, applyNetwork, lanAddresses, openFirewall, firewallBlocks, parseBlocks };
