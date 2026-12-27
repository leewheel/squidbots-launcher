'use strict';
//By leewheel 2026年11月4日 服务归属判定测试：端口后面的进程必须是“本服务自己的 exe”才算我们的服务，
// 系统里、别的项目里的 mysqld.exe 一律不算（老大规则：不属于 Server\mysql 的 MySQL 不许显示为运行状态）。
const test = require('node:test');
const assert = require('node:assert');
const fs = require('node:fs');
const os = require('node:os');
const path = require('node:path');
const { ServerControl, ensureWorldConsole } = require('../src/server-control.cjs');

const ROOT = path.resolve('D:\\CoA\\Server');
const control = () => new ServerControl({
  root: ROOT,
  services: [
    { id: 'mysql', name: 'MySQL 数据库', port: 3396, exe: 'mysql/bin/mysqld.exe', args: [], cwd: '.', alternatives: [], start: null, stop: null },
    { id: 'world', name: '世界服务器', port: 8085, exe: 'worldserver.exe', args: [], cwd: '.', start: null, stop: null,
      alternatives: [{ exists: 'CoA-Bots/Core/worldserver.exe', label: 'with CoA Bots', start: { exe: 'CoA-Bots/Core/worldserver.exe', args: [], timeout: 60 } }] },
    { id: 'relay', name: '管理脚本', port: 3443, exe: '', args: [], cwd: '.', start: { exe: 'Scripts/manage.exe', args: [], timeout: 60 }, stop: null, alternatives: [] },
  ],
});

const service = id => control().services.find(item => item.id === id);

test('MySQL counts as ours only when it is the repack own mysql\\bin\\mysqld.exe', () => {
  const found = control();
  const mysql = service('mysql');
  assert.equal(found.ownsExe(mysql, path.join(ROOT, 'mysql', 'bin', 'mysqld.exe')), true, '本包的数据库');
  assert.equal(found.ownsExe(mysql, path.join(ROOT, 'mysql', 'BIN', 'MYSQLD.EXE')), true, '大小写不同也算');
  assert.equal(found.ownsExe(mysql, path.resolve('E:\\OtherProject\\Server\\mysql\\bin\\mysqld.exe')), false, '别的项目的 MySQL 不算');
  assert.equal(found.ownsExe(mysql, path.resolve('C:\\Program Files\\MySQL\\bin\\mysqld.exe')), false, '系统装的 MySQL 不算');
  assert.equal(found.ownsExe(mysql, path.join(ROOT, 'Backups', 'mysqld.exe')), false, '包内别处的同名程序不算');
  assert.equal(found.ownsExe(mysql, ''), false, '读不到路径不算');
});

test('a service with an alternative exe accepts both of them and nothing else', () => {
  const found = control();
  const world = service('world');
  assert.equal(found.ownsExe(world, path.join(ROOT, 'worldserver.exe')), true);
  assert.equal(found.ownsExe(world, path.join(ROOT, 'CoA-Bots', 'Core', 'worldserver.exe')), true, '带机器人的世界服也是本服务');
  assert.equal(found.ownsExe(world, path.resolve('F:\\Another\\worldserver.exe')), false);
});

test('a script-started service falls back to "inside the repack folder"', () => {
  const found = control();
  const relay = service('relay');
  assert.equal(found.ownsExe(relay, path.join(ROOT, 'Scripts', 'manage.exe')), true);
  assert.equal(found.ownsExe(relay, path.resolve('E:\\Windows\\evil.exe')), false);
});

//By leewheel 2026-11-05 RA 远程控制台自愈回归测试：主服 conf 里 Ra.Enable = 0 会让控制台命令全部失灵
function tempServer(t, conf, raPort = 3443) {
  const root = fs.mkdtempSync(path.join(os.tmpdir(), 'coa-ra-'));
  t.after(() => fs.rmSync(root, { recursive: true, force: true }));
  for (const dir of ['configs', 'Settings']) fs.mkdirSync(path.join(root, dir), { recursive: true });
  fs.writeFileSync(path.join(root, 'worldserver.exe'), ''); // 让布局识别成发布版 flat 结构
  fs.writeFileSync(path.join(root, 'configs', 'worldserver.conf'), conf);
  fs.writeFileSync(path.join(root, 'Settings', 'repack.json'), JSON.stringify({ raPort, raUsername: 'local', raPassword: 'local' }));
  return root;
}
const confOf = root => fs.readFileSync(path.join(root, 'configs', 'worldserver.conf'), 'utf8');
const backupsOf = root => fs.readdirSync(path.join(root, 'configs')).filter(name => name.startsWith('worldserver.conf.bak-'));

test('主服 Ra.Enable = 0 时，启动前自动打开 RA 并留一份备份', async t => {
  const root = tempServer(t, 'LogsDir = "logs"\r\nRa.Enable = 0\r\nRa.IP = "127.0.0.1"\r\nRa.Port = 3443\r\n');
  await ensureWorldConsole(root);
  assert.match(confOf(root), /Ra\.Enable = 1/);
  assert.equal(backupsOf(root).length, 1, '改前必须留备份');
});

test('Ra.Port 与 repack.json 不一致时对齐，RA 只绑本机回环地址', async t => {
  const root = tempServer(t, 'Ra.Enable = 0\nRa.IP = "0.0.0.0"\nRa.Port = 9999\n', 3543);
  await ensureWorldConsole(root);
  const conf = confOf(root);
  assert.match(conf, /Ra\.Enable = 1/);
  assert.match(conf, /Ra\.Port = 3543/);
  assert.match(conf, /Ra\.IP = "127\.0\.0\.1"/);
});

test('配置本来就正确时不动文件、不产生备份', async t => {
  const conf = 'Ra.Enable = 1\nRa.IP = "127.0.0.1"\nRa.Port = 3443\n';
  const root = tempServer(t, conf);
  await ensureWorldConsole(root);
  assert.equal(confOf(root), conf);
  assert.equal(backupsOf(root).length, 0);
});

test('配置里缺 Ra 键时补齐，不破坏已有内容', async t => {
  const root = tempServer(t, 'LogsDir = "logs"\n');
  await ensureWorldConsole(root);
  const conf = confOf(root);
  assert.match(conf, /LogsDir = "logs"/);
  assert.match(conf, /Ra\.Enable = 1/);
  assert.match(conf, /Ra\.Port = 3443/);
  assert.match(conf, /Ra\.IP = "127\.0\.0\.1"/);
});
//End By leewheel

//By leewheel 2026年11月11日 回归测试：修复「玩家点停止却弹『服务启动失败』」。
// stop() 进行中（states='stopping'）时 status() 必须一律报 'stopping'——哪怕端口已关、进程已退。
// 原状态机在那个窗口直落 'stopped'，崩溃侦测（noteServiceStates）只看「上一拍不是 stopping
// → 这一拍 stopped」，就把玩家的主动停止误判成「服务自己挂了」。
const net = require('node:net');
const stopTestControl = (t, port) => {
  const root = fs.mkdtempSync(path.join(os.tmpdir(), 'coa-stop-'));
  t.after(() => fs.rmSync(root, { recursive: true, force: true }));
  return new ServerControl({
    root,
    services: [{ id: 'world', name: '世界服务器', port, exe: 'worldserver.exe', args: [], cwd: '.', start: null, stop: null, alternatives: [] }],
  });
};

test('停止进行中、端口已关、进程已退：必须仍报 stopping，不得直落 stopped', async t => {
  const found = stopTestControl(t, 18085);
  found.states.set('world', 'stopping');
  const [row] = await found.status();
  assert.equal(row.state, 'stopping', '玩家主动停止期间，崩溃侦测要靠这个状态跳过，否则误报「服务启动失败」');
});

test('停止进行中、端口还开着：报 stopping', async t => {
  const server = net.createServer();
  await new Promise(resolve => server.listen(18086, '127.0.0.1', resolve));
  t.after(() => server.close());
  const found = stopTestControl(t, 18086);
  found.states.set('world', 'stopping');
  const [row] = await found.status();
  assert.equal(row.state, 'stopping');
});

test('崩溃场景（无 transient、端口已关）：仍报 stopped，才会被侦测为「服务自己挂了」', async t => {
  const found = stopTestControl(t, 18087);
  const [row] = await found.status();
  assert.equal(row.state, 'stopped', '真崩溃必须照常上报，修复不能把侦测一起关掉');
});

test('启动进行中、端口未开：报 starting', async t => {
  const found = stopTestControl(t, 18088);
  found.states.set('world', 'starting');
  const [row] = await found.status();
  assert.equal(row.state, 'starting');
});
//End By leewheel

//By leewheel 20261212 世界服「启动完成」的判据回归测试。
// 老大实测的问题：worldserver 端口一开（8085 早在数据库/地图加载前就 bind），启动器就判定启动完成，
// 紧接着去起 authserver —— 玩家看到的是「世界服还没启动完，登录服已经起来了」。
// 现在要等核心自己打印完成行，这个测试钉住「哪一行算完成、哪一行不算」。
test('世界服只有日志里出现完成行才算启动完成（端口开着不算）', t => {
  const root = fs.mkdtempSync(path.join(os.tmpdir(), 'coa-ready-'));
  t.after(() => fs.rmSync(root, { recursive: true, force: true }));
  fs.mkdirSync(path.join(root, 'logs'), { recursive: true });
  const log = path.join(root, 'logs', 'launcher-world.log');
  const found = new ServerControl({ root, services: [] });

  assert.equal(found.logShowsReady('world'), false, '日志还没建 → 未就绪');

  // 这个阶段端口已经在听，但核心还在加载：必须判未就绪
  fs.writeFileSync(log, [
    '==== 2026-12-12T06:00:00.000Z started by the launcher ====',
    'Initializing Scripts...',
    'Initialize Data Stores...',
    '>> Initialized 113 Data Stores in 846 ms',
    '>> Pool handling system initialized, 2812 pools will be spawned by default in 36 ms',
    'Initializing SpellInfo Precomputed Data...',
  ].join('\r\n'));
  assert.equal(found.logShowsReady('world'), false, '还在初始化 → 未就绪（以前这里就已经算成功了）');

  // 实测日志里那一行（发布端 12-07 与 12-11 两份都长这样）
  fs.appendFileSync(log, '\r\nWORLD: World Initialized In 0 Minutes 36 Seconds\r\n');
  assert.equal(found.logShowsReady('world'), true, '出现「World Initialized In」→ 就绪');

  // 同一处的另一行：核心自报 ready（换核心版本时用它兜底）
  fs.writeFileSync(log, 'AzerothCore rev. b952d7098aeb 2026-12-11 05:29:21 +0800 (main branch) (Win64, RelWithDebInfo, Static) (worldserver-daemon) ready...\r\n');
  assert.equal(found.logShowsReady('world'), true, '出现「(worldserver-daemon) ready...」→ 就绪');
});

test('startAll 的顺序不变：数据库 → 世界服 → 其它，登录服永远最后', async () => {
  const order = [];
  const found = new ServerControl({
    root: ROOT,
    services: [
      { id: 'mysql', name: 'MySQL', port: 13996, exe: 'mysql/bin/mysqld.exe', args: [], cwd: '.', alternatives: [] },
      { id: 'world', name: '世界服', port: 18095, exe: 'worldserver.exe', args: [], cwd: '.', alternatives: [] },
      { id: 'auth', name: '登录服', port: 13724, exe: 'authserver.exe', args: [], cwd: '.', alternatives: [] },
    ],
  });
  found.start = async id => { order.push(id); };
  await found.startAll();
  assert.deepEqual(order, ['mysql', 'world', 'auth'], '登录服必须在世界服之后');
});
