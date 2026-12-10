'use strict';
// The SquidBots dashboard (CoA-Bots/Dashboard/squidbots.py): started with the repack's own Python,
// local only (it listens on localhost), shown inside the launcher, stopped with it.
const fs = require('node:fs');
const fsp = require('node:fs/promises');
const net = require('node:net');
const path = require('node:path');
const { spawn } = require('node:child_process');
//By leewheel 2026年12月8日 面板状态要核对监听者是不是 python；复用进程表（一次 tasklist，缓存 3 秒），
// 不再为一次状态查询冷启 PowerShell。
const { processTable } = require('./proc-table.cjs');
//End By leewheel

const portOpen = port => new Promise(resolve => {
  const socket = net.connect({ host: '127.0.0.1', port });
  socket.setTimeout(800);
  socket.once('connect', () => { socket.destroy(); resolve(true); });
  socket.once('timeout', () => { socket.destroy(); resolve(false); });
  socket.once('error', () => resolve(false));
});

//By leewheel 20261202 dashboard.json 里的 configDir（读不到就当空串），bug_162 用它判断配置有没有被改动
function readConfigDir(file) {
  try {
    return String(JSON.parse(fs.readFileSync(file, 'utf8')).configDir || '');
  } catch { return ''; }
}

//By leewheel 20261202 端口被谁占着：netstat -ano 里找 LISTENING 那一行，拿 PID。
// 只用于「配置变了要把旧面板换掉」这一处，查不到就返回 0（那就什么都不做，绝不瞎杀）。
const portOwnerPid = port => new Promise(resolve => {
  const { execFile } = require('node:child_process');
  execFile('netstat.exe', ['-ano', '-p', 'TCP'], { windowsHide: true, maxBuffer: 8 << 20 }, (error, stdout) => {
    if (error) return resolve(0);
    const wanted = `:${port}`;
    for (const line of String(stdout).split(/\r?\n/)) {
      const cols = line.trim().split(/\s+/);
      // 形如：TCP  127.0.0.1:8088  0.0.0.0:0  LISTENING  12345
      if (cols.length >= 5 && /^TCP$/i.test(cols[0]) && cols[3].toUpperCase() === 'LISTENING'
        && cols[1].endsWith(wanted) && (cols[1].match(/:/g) || []).length === 1) {
        const pid = Number(cols[4]);
        if (pid > 0) return resolve(pid);
      }
    }
    resolve(0);
  });
});

class Dashboard {
  constructor({ botsFolder = 'CoA-Bots' } = {}) {
    this.botsFolder = botsFolder;
    this.child = null;
    this.root = '';
  }

  paths(root) {
    // CoA Bots 2.x keeps it in Tools\Dashboard, older ones in Dashboard.
    const tools = path.join(root, this.botsFolder, 'Tools', 'Dashboard');
    const folder = fs.existsSync(path.join(tools, 'squidbots.py')) ? tools : path.join(root, this.botsFolder, 'Dashboard');
    return { folder, script: path.join(folder, 'squidbots.py'), python: path.join(root, 'Runtime', 'python', 'python.exe'), settings: path.join(folder, 'dashboard.json') };
  }

  async port(root) {
    try { return Number(JSON.parse(await fsp.readFile(this.paths(root).settings, 'utf8')).port) || 8088; } catch { return 8088; }
  }

  async status(root) {
    if (!root) return { available: false };
    const { script, python } = this.paths(root);
    const available = fs.existsSync(script) && fs.existsSync(python);
    const port = await this.port(root);
    const open = available && await portOpen(port);
    //By leewheel 2026年12月8日 老大实弹：机器面板整页白屏。8088 被 E 盘另一个整合包的 worldserver.exe 占着，
    // status() 原来只看「端口能连上」就报运行，于是把别人的世界服塞进 iframe，渲染出来是一片白。
    // 现在要核对监听者：本启动器自己起的面板进程（child.pid）直接算；否则监听者必须是本包的 python.exe。
    // 查不到 PID（权限/竞态）时宁可判「没在跑」，给玩家启动按钮，也不塞一个来路不明的页面。
    let running = false;
    let blockedBy = '';
    if (open) {
      const owner = await portOwnerPid(port);
      const mine = !!this.child && this.root === root && Number(this.child.pid) === owner;
      const row = (await processTable().catch(() => [])).find(item => item.pid === owner);
      const minePython = !!row && /^python(?:w)?\.exe$/i.test(String(row.name || ''));
      running = mine || minePython;
      if (!running) blockedBy = owner ? `PID ${owner}` : '未知程序';
    }
    //End By leewheel
    let version = '';
    try { version = /^##\s*([\d.]+)/m.exec(fs.readFileSync(path.join(this.paths(root).folder, 'CHANGELOG.md'), 'utf8'))?.[1] || ''; } catch {}
    //By leewheel 20261210 修复 bug_210「机器人面板整页空白」
    // iframe 地址原来是 http://localhost:<port>/，Electron 44（Chromium 138）在 conquest:// 这个
    // secure 上下文里对 localhost 做了额外处理：请求拿不到面板页面，框里一片空白（实测同一份面板，
    // 127.0.0.1 能完整渲染、localhost 空白）。面板的 python 服务只绑 IPv4 127.0.0.1，
    // 所以这里一律用 127.0.0.1，和 portOpen/portOwnerPid 探测用的地址保持一致，不再依赖名字解析。
    return { available, running, blockedBy, managed: !!this.child && this.root === root, port, url: `http://127.0.0.1:${port}/`, version };
    //End By leewheel
  }

  //By leewheel 2026年11月8日 仪表盘必须连「这个整合包自己的」数据库和配置：
  // squidbots.py 默认只认 <repack>\Settings\database.json、<repack>\mysql\bin\mysql.exe、
  // <repack>\(CoA-Bots\)Core\configs\modules，而本整合包是 Server\configs\worldserver.conf、
  // Server\mysql\bin\mysql.exe、Server\configs\modules —— 对不上就既连不上库、也读不到机器人设置，
  // 面板起来也是空的。这里在启动前把实际路径与连接参数写进 dashboard.json（玩家原有的
  // port / footer 等键一律保留），玩家换安装目录、换数据库端口都不用自己改配置。
  dbInfo(root) {
    try {
      const text = fs.readFileSync(path.join(root, 'Server', 'configs', 'worldserver.conf'), 'utf8');
      const line = /^WorldDatabaseInfo\s*=\s*"([^"]+)"/m.exec(text);
      if (!line) return null;
      const [host, port, user, password] = line[1].split(';');
      return { host: host || '127.0.0.1', port: port || '3306', user: user || 'acore', password: password || '' };
    } catch { return null; }
  }

  //By leewheel 20261202 这里原来有一个 modulesConfigDir()：按「哪个国度正在跑」去挑 configs\modules，
  // 结果把全局 configDir 写成了别的国度，主服因此按 rndlv 之类的前缀找机器人，面板永远 0 个（bug_162）。
  // 仪表盘 2.8 起非主服国度自己会读 Royaumes\<key>\configs\modules，根本不需要这里替它算，已整个删掉。

  syncSettings(root, options) {
    const { settings } = this.paths(root);
    let current = {};
    try { current = JSON.parse(fs.readFileSync(settings, 'utf8')); } catch {}
    const next = { ...current, repack: root };
    //By leewheel 20261202 修复 bug_162：面板机器人全部显示 0
    // 这里曾经（bug_161）按「当前正在跑的国度」把 configDir 写成 Royaumes\<key>\configs\modules。
    // 那是错的：仪表盘 2.8 起**只有主服（coa）读这个全局 configDir**，其他国度它自己会去
    // Royaumes\<key>\configs\modules 取。全局值一旦被写成 living 等国度，主服就会拿别人的
    // AiPlayerbot.RandomBotAccountPrefix（rndlv）去 acore_characters 里找机器人，一条都找不到
    // →「0 个机器人在线」。
    // 所以这里恒定写回主服那份；别的国度不依赖它。
    //By leewheel 20261204 修复 bug_173：鲜活世界等国度「0 个机器人在线」
    //  dashboard 2.8 起自己会按 Royaumes\<key> 给每个国度单独算 configs\modules 和 Logs\bot-status.json，
    //  但只要全局 configDir 指在主服那份，主服以外的国度就会拿主服的 AiPlayerbot.RandomBotAccountPrefix
    //  （rndbot）去自己那个 acore_characters_living 库里找机器人 —— 一条都找不到 → 0 个。
    //  正确做法：全局 configDir 只在「这次要起的是主服面板」时才写；起多国度面板时不写死，
    //  留给 realms.py 按国度自己取。configDir 由 start() 的 realmKey 决定（见下）。
    const mainOnly = !options || !options.realmKey;
    if (mainOnly) {
      const modules = path.join(root, 'Server', 'configs', 'modules');
      if (fs.existsSync(modules)) next.configDir = modules;
    } else if (next.configDir && String(next.configDir).includes(`${path.sep}configs${path.sep}modules`)) {
      // 非主服面板：别把主服那份留在全局里，避免它盖掉国度自己的配置
      delete next.configDir;
    }
    //End By leewheel
    const mysqlExe = path.join(root, 'Server', 'mysql', 'bin', 'mysql.exe');
    if (fs.existsSync(mysqlExe)) next.mysqlExe = mysqlExe;
    const info = this.dbInfo(root);
    if (info) {
      // --password= 即使为空也要写成等号形式，否则 mysql.exe 会停在键盘上等输入
      next.mysqlArgs = [`-h${info.host}`, `-P${info.port}`, `-u${info.user}`, `--password=${info.password}`, '--default-character-set=utf8mb4'];
    }
    //By leewheel 2026年11月8日 仪表盘 2.9.x 新增健康页 / 拍卖行 / 国度页 / 装备库，
    // 它们默认按上游整合包的 Core\... 结构去找程序、日志、崩溃目录和 dbc，本包是 Server\...，
    // 缺了这些路径就只有空面板。这里把本包的真实位置一并写进去（存在才写，不猜）。
    const at = (rel) => path.join(root, ...rel.split('/'));
    if (fs.existsSync(at('Server/worldserver.exe'))) next.worldserverPath = at('Server/worldserver.exe');
    if (fs.existsSync(at('Server/logs'))) {
      // coaLog 的所在目录同时决定 Chat.log / BotLoot.log / bot-status.json 的位置
      next.coaLog = at('Server/logs/Playerbots.log');
    }
    if (fs.existsSync(at('Server/Crashes'))) next.crashesDir = at('Server/Crashes');
    if (fs.existsSync(at('Server/ClientData/dbc/AreaTable.dbc'))) next.dbcDir = at('Server/ClientData/dbc');
    if (fs.existsSync(at('Client/Data/common.MPQ'))) next.gameClient = at('Client');
    // 设置由启动器统一写 .conf（每次启服都会重写），仪表盘只读，不重复提供编辑页
    next.settingsPage = false;
    try { fs.writeFileSync(settings, `${JSON.stringify(next, null, 2)}\n`, 'utf8'); } catch { return false; }
    return true;
  }
  //End By leewheel

  async start(root) {
    const { folder, script, python } = this.paths(root);
    if (!fs.existsSync(script)) throw new Error('The bots dashboard is not installed with this server (install the bots).');
    if (!fs.existsSync(python)) throw new Error('This repack has no Python (Runtime/python).');
    //By leewheel 2026年11月8日 先把实际路径/连接参数同步进 dashboard.json，再拉起 python
    //（configDir 固定写主服那份，理由见 syncSettings 里的 bug_162 注释）
    const { settings } = this.paths(root);
    const configDirBefore = readConfigDir(settings);
    this.syncSettings(root);
    const configDirAfter = readConfigDir(settings);
    //End By leewheel
    const port = await this.port(root);
    if (await portOpen(port)) {
      //By leewheel 20261202 bug_162 收尾：面板只在启动时读一次 dashboard.json。
      // 如果这次同步改动了 configDir，而 8088 上已经有一个面板在跑（可能是上一次留下的、
      // 甚至别的安装目录起的），它用的还是旧前缀，界面会一直显示 0 个机器人。
      // 这种情况必须把它换掉重开，否则改了配置等于没改。
      if (configDirBefore && configDirAfter && configDirBefore !== configDirAfter) {
        const pid = await portOwnerPid(port);
        if (pid) {
          spawn('taskkill.exe', ['/PID', String(pid), '/T', '/F'], { windowsHide: true, stdio: 'ignore' });
          const until = Date.now() + 10000;
          while (Date.now() < until && await portOpen(port)) await new Promise(resolve => setTimeout(resolve, 250));
        }
      }
      if (await portOpen(port)) return this.status(root);
    }
    if (this.child) this.stop();
    await fsp.mkdir(path.join(root, 'logs'), { recursive: true });
    const log = fs.createWriteStream(path.join(root, 'logs', 'launcher-dashboard.log'), { flags: 'a' });
    log.write(`\n==== ${new Date().toISOString()} squidbots.py ====\n`);
    const child = spawn(python, ['-B', script], { cwd: folder, windowsHide: true, stdio: ['ignore', 'pipe', 'pipe'] });
    child.stdout.pipe(log);
    child.stderr.pipe(log);
    this.child = child;
    this.root = root;
    let exited = null;
    child.once('exit', code => { exited = code; if (this.child === child) this.child = null; });
    const deadline = Date.now() + 30000;
    while (Date.now() < deadline) {
      if (await portOpen(port)) return this.status(root);
      if (exited !== null) throw new Error(`The dashboard stopped at once (code ${exited}). See logs/launcher-dashboard.log.`);
      await new Promise(resolve => setTimeout(resolve, 400));
    }
    throw new Error('The dashboard did not answer in 30 seconds. See logs/launcher-dashboard.log.');
  }

  stop() {
    const child = this.child;
    this.child = null;
    if (!child || child.exitCode !== null) return;
    // The dashboard runs a few threads: end the whole process tree.
    if (process.platform === 'win32') spawn('taskkill.exe', ['/PID', String(child.pid), '/T', '/F'], { windowsHide: true, stdio: 'ignore' });
    else child.kill();
  }
}

module.exports = { Dashboard, portOpen };
