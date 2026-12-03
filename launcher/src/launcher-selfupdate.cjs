'use strict';
//By leewheel 2026年11月9日 启动器自身的在线更新（不依赖 electron-updater）：
//  为什么不用 electron-updater：本启动器发布的是 **portable 单文件 exe**（不是 NSIS 安装包），
//  electron-updater 的 quitAndInstall 只能装 NSIS 包，portable 下会直接报“不支持”。
//  所以整条链路自己做，分成四步，每步都可单独验证：
//   1) 查版本：国内 CDN（jsDelivr）→ 镜像反代 GitHub API → GitHub API 直连，三条通道，谁先通用谁；
//   2) 下载：镜像前缀优先（gh-proxy / ghfast …），支持断点续传（Range），带“没动静”看门狗；
//   3) 校验：sha256（release 资产的 digest / 发布说明里的 sha256 行 / 同名 .sha256 资产）+ PE 头 + 体积；
//   4) 自替换：落成 <启动器目录>\CoA启动器.new.exe，再由 <启动器目录>\Update\Update.exe 强杀整棵进程树后覆盖。
//      （运行中的 exe 在 Windows 上既不能改名也不能覆盖，必须由外部程序做，见 launcher-swap.cjs）
const fs = require('node:fs');
const fsp = require('node:fs/promises');
const path = require('node:path');
const crypto = require('node:crypto');
const { once } = require('node:events');
//By leewheel 2026年11月30日 启动器自身更新（375 MB 的 exe）也走分段并发：
// release-update.cjs 里那套探测 + 分段实现已经过实测（GitHub 资产是 Azure Blob，支持 Range，
// 无并发封顶；382 MB 的包单连接 66s → 4 段 47s）。这里只在「全新下载 + 包够大」时委托过去，
// 有半截 .part 的情况仍旧走下面的单连接续传 —— 续传比重新分段省流量。
const {
  mirrorCandidates, parseVersion, compareVersions, downloadOnce: downloadOnceSegmented,
} = require('./release-update.cjs');

// 仓库与发版规则：老大用 Release title = COA-LAUNCHER-<版本号>，资产名自带版本号。
const DEFAULT_REPO = 'leewheel/squidbots-launcher';
const RELEASE_TITLE_PREFIX = 'COA-LAUNCHER-';
// 版本号形如 1.0.202611091830（1.0.yyyymmddHHMM，精确到分钟，避免同一小时撞号）
const VERSION_RE = /^\d+\.\d+\.\d+$/;
const USER_AGENT = 'CoA-Launcher-SelfUpdate';

// 国内镜像（前缀反代）。顺序 = 尝试顺序，主力在最前。
const DEFAULT_MIRRORS = [
  'https://gh-proxy.com/',
  'https://ghfast.top/',
  'https://ghfile.geekertao.top/',
  'https://ghproxy.net/',
  'https://github.moeyy.xyz/',
  'https://hub.gitmirror.com/',
  'https://ghproxy.cc/',
  'https://gh.llkk.cc/',
];

// jsDelivr 三个入口（国内各线路速度不同，挨个试）。它读的是仓库里的纯文本清单，几十字节，最快。
const JSDELIVR_HOSTS = ['https://cdn.jsdelivr.net', 'https://fastly.jsdelivr.net', 'https://gcore.jsdelivr.net'];
//By leewheel 2026年11月12日 清单通道的兜底：raw.githubusercontent 只缓存几分钟，不像 jsDelivr 的分支缓存
// 能压上十几小时。国内偶尔连不上，所以放在 jsDelivr 之后，只在那边全挂时才用它。
const RAW_HOST = 'https://raw.githubusercontent.com';
// 两条通道各给 15 秒：谁先回都不算数，必须两条都问过再比版本（查询很快，正常都在 1 秒内）。
const CHANNEL_WINDOW = 15000;

function repoOf(value) {
  const text = String(value || '').trim();
  return /^[\w.-]+\/[\w.-]+$/.test(text) ? text : DEFAULT_REPO;
}

//By leewheel 2026年11月9日 ⚠️ compareVersions 接受**字符串**（它内部自己 parseVersion）。
// 这里曾经先把 parseVersion 的结果传进去，等于把数组又 "1,0,202611091830,0" 解析了一遍，
// 只会取到开头的 1 → 任何版本都被判成“一样新”，自动更新永远不会触发。回归测试钉住了这条。
function isNewer(candidate, current) {
  const a = cleanVersion(candidate) || String(candidate || '').trim();
  const b = cleanVersion(current) || String(current || '').trim();
  if (!a || !b) return false;
  return compareVersions(a, b) > 0;
}

//By leewheel 2026年11月9日 版本号只认 1.0.yyyymmddHHMM 这种三段数字；带前缀（v、COA-LAUNCHER-）先剥掉。
function cleanVersion(value) {
  const text = String(value || '').trim().replace(/^v/i, '');
  return VERSION_RE.test(text) ? text : '';
}

function hostOf(url) {
  try { return new URL(String(url)).host; } catch { return String(url || '').slice(0, 60); }
}

async function fetchText(url, { fetchImpl = fetch, timeout = 15000, headers = {}, signal } = {}) {
  const response = await fetchImpl(url, {
    headers: { 'User-Agent': USER_AGENT, ...headers },
    redirect: 'follow',
    cache: 'no-store',
    signal: signal || AbortSignal.timeout(timeout),
  });
  if (!response.ok) throw new Error(`HTTP ${response.status}`);
  const text = await response.text();
  if (text.length > 2 * 1024 * 1024) throw new Error('返回内容过大');
  return text;
}

// ---------------------------------------------------------------- 查版本

// 仓库里的纯文本清单（由 scripts/write-launcher-release.cjs 在打包后生成，随仓库推送）：
//   { version, title, asset, size, sha256, notes, at }
// 这是最轻、最稳的一条通道：几十字节，jsDelivr 在国内有节点，且不受 GitHub API 限流影响。
async function fromManifest({ repo, branch = 'main', fetchImpl, signal }) {
  //By leewheel 2026年11月12日 jsDelivr 的 `${repo}@${branch}` 是按**分支**缓存的，实测有过
  // 拿到的清单比真实最新版落后好几个版本（本轮实弹：清单给 2146，GitHub 上已经是 0422）。
  // 所以：① 每个地址都带一个“按分钟变化”的时间戳参数，能绕开就绕开；
  //       ② 几个入口**并发**打，收齐后取版本号最高的那份 —— 某条线路缓存住了旧清单也压不住新版；
  //       ③ 最后再加一个 raw.githubusercontent 兜底（它只缓存几分钟，不像 CDN 能压十几小时）。
  const bucket = Math.floor(Date.now() / 60000);
  const urls = [
    ...JSDELIVR_HOSTS.map(host => `${host}/gh/${repo}@${branch}/launcher-release.json?t=${bucket}`),
    `${RAW_HOST}/${repo}/${branch}/launcher-release.json`,
  ];
  const { values, failures } = await gather(urls, async url => {
    const text = await fetchText(url, { fetchImpl, signal, timeout: 12000 });
    const data = JSON.parse(text);
    const version = cleanVersion(data.version);
    if (!version) throw new Error('清单里的版本号不合法');
    const asset = String(data.asset || '');
    return {
      version, notes: String(data.notes || ''), asset, size: Number(data.size) || 0,
      sha256: String(data.sha256 || '').toLowerCase(),
      title: String(data.title || `${RELEASE_TITLE_PREFIX}${version}`),
      //By leewheel 2026年11月9日 清单原来不带下载地址 —— 而清单是**主力通道**，一命中就直接进下载，
      // 于是每次真更新都报“这个版本没有下载地址”。地址按 GitHub Releases 的固定规律拼，三种写法依次试：
      //   ① tag 就叫版本号（本仓库的发版习惯） ② tag 是 v+版本号 ③ 按资产名取“最新发布”里的同名文件
      // 第 ③ 条是为了 tag 命名换了也能下；SHA-256 会把关，取错文件不会被当成好 exe 顶上去。
      //By leewheel 2026年12月3日 ⚠️ 老大发版的 tag 是 **COA-LAUNCHER-<版本号>**，不是裸版本号。
      // 老代码只拼了「版本号 / v版本号 / latest」三种写法，实测前两种全是 404（本机实弹：
      // 9 个镜像里只有 latest 那条能命中，等于把 8 个镜像白扔了，只剩 3 个可用源在跑）。
      // 现在把真实 tag 写在第一位；latest 仍留最后兜底（只保留一份 Release，它也永远指对）。
      url: String(data.url || (asset ? `https://github.com/${repo}/releases/download/${RELEASE_TITLE_PREFIX}${version}/${asset}` : '')),
      urls: asset ? [
        `https://github.com/${repo}/releases/download/${RELEASE_TITLE_PREFIX}${version}/${asset}`,
        `https://github.com/${repo}/releases/download/${version}/${asset}`,
        `https://github.com/${repo}/releases/download/v${version}/${asset}`,
        `https://github.com/${repo}/releases/latest/download/${asset}`,
      ] : [],
      source: `清单（${hostOf(url)}）`,
    };
  });
  if (!values.length) throw new Error(failures.join('；'));
  values.sort((a, b) => compareVersions(b.version, a.version) || downloadScore(b) - downloadScore(a));
  return values[0];
}

// GitHub Releases：标题形如 COA-LAUNCHER-1.0.202611091830，资产 = 启动器 exe。
//By leewheel 2026年11月18日 老大定案只保留一个版本（带打赏），渠道机制已删除，这里恢复单一判定。
function pickRelease(list) {
  if (!Array.isArray(list)) return null;
  const rows = list.filter(item => item && !item.draft);
  // 先按标题前缀找（老大发版规则），再退回第一个带 exe 资产的正式版
  const titled = rows.find(item => String(item.name || '').toUpperCase().startsWith(RELEASE_TITLE_PREFIX));
  const withExe = rows.find(item => (item.assets || []).some(asset => /\.exe$/i.test(asset.name || '')));
  return titled || withExe || null;
}

function versionFromRelease(release) {
  const fromTitle = cleanVersion(String(release?.name || '').toUpperCase().replace(RELEASE_TITLE_PREFIX, ''));
  if (fromTitle) return fromTitle;
  return cleanVersion(release?.tag_name || '') || '';
}

function sha256FromBody(body, assetName) {
  const text = String(body || '');
  // 认三种写法：`<资产名> sha256=<hex>`、`sha256: <hex>`、裸的 64 位 hex 紧跟在资产名后
  const escaped = assetName ? assetName.replace(/[.*+?^${}()|[\]\\]/g, '\\$&') : '';
  const patterns = [
    escaped ? new RegExp(`${escaped}[^0-9a-f]{0,40}([0-9a-f]{64})`, 'i') : null,
    /sha-?256\s*[:=]\s*([0-9a-f]{64})/i,
    /([0-9a-f]{64})/i,
  ].filter(Boolean);
  for (const pattern of patterns) {
    const found = pattern.exec(text);
    if (found) return found[1].toLowerCase();
  }
  return '';
}

function assetOf(release, version) {
  const assets = (release?.assets || []).filter(asset => /\.exe$/i.test(asset.name || ''));
  if (!assets.length) return null;
  // 优先名字里带版本号的，其次最大的那个（启动器约 375MB）
  const named = assets.find(asset => version && asset.name.includes(version));
  const asset = named || assets.slice().sort((a, b) => (b.size || 0) - (a.size || 0))[0];
  return {
    name: asset.name,
    size: Number(asset.size) || 0,
    url: String(asset.browser_download_url || ''),
    // GitHub 2024 年起给每个资产算 digest，形如 "sha256:abc..."，拿到了就不必再读发布说明
    sha256: (/^sha256:([0-9a-f]{64})$/i.exec(String(asset.digest || '')) || [])[1]?.toLowerCase() || '',
  };
}

async function fromGithubApi({ repo, mirrors, fetchImpl, signal }) {
  const api = `https://api.github.com/repos/${repo}/releases?per_page=10`;
  //By leewheel 2026年11月12日 镜像与直连**并发**打，谁先回用谁。
  // 原来是挨个试（每个 15 秒超时），镜像不通时整条通道要几百秒，外层 15 秒窗口一到就判超时，
  // 于是“GitHub 明明有新版”也查不出来 —— 实弹见本轮玩家反馈。
  const urls = [...mirrors.map(prefix => `${prefix}${api}`), api];
  const { values, failures } = await gather(urls, async url => {
    const text = await fetchText(url, { fetchImpl, signal, timeout: 15000, headers: { Accept: 'application/vnd.github+json' } });
    const list = JSON.parse(text);
    if (!Array.isArray(list) && list?.message) throw new Error(String(list.message).slice(0, 60));
    const release = pickRelease(list);
    if (!release) throw new Error('还没有发布带 exe 的版本');
    const version = versionFromRelease(release);
    if (!version) throw new Error('发布标题里没有可识别的版本号');
    const asset = assetOf(release, version);
    if (!asset?.url) throw new Error('这个版本没有 exe 资产');
    return {
      version,
      notes: String(release.body || ''),
      asset: asset.name,
      size: asset.size,
      sha256: asset.sha256 || sha256FromBody(release.body, asset.name),
      // 资产地址走镜像下载：这里只负责告诉调用方“GitHub 上的原始地址”
      url: asset.url,
      tag: String(release.tag_name || ''),
      source: `GitHub Releases（${hostOf(url)}）`,
    };
  }, { grace: 1500 });
  if (!values.length) throw new Error(failures.join('；'));
  values.sort((a, b) => compareVersions(b.version, a.version) || downloadScore(b) - downloadScore(a));
  return values[0];
}

/**
 * 并发打一组地址，收齐后返回全部成功结果与失败明细。
 *  - 第一个成功后最多再等 `grace` 毫秒就把已有的收下（慢线路不拖后腿）；
 *  - 全部跑完立刻返回；超过 `hard` 毫秒强制收摊。
 * 多个源返回的版本可能不一致（CDN 缓存），所以拿回**全部**再由调用方挑最高的那条。
 */
function gather(urls, parse, { grace = 2500, hard = 15000 } = {}) {
  const values = [];
  const failures = [];
  let left = urls.length;
  let done = false;
  return new Promise(resolve => {
    const finish = () => {
      if (done) return;
      done = true;
      clearTimeout(hardTimer);
      clearTimeout(graceTimer);
      resolve({ values, failures });
    };
    const hardTimer = setTimeout(finish, hard);
    hardTimer.unref?.();
    let graceTimer = null;
    for (const url of urls) {
      (async () => {
        try {
          values.push(await parse(url));
          if (!graceTimer) {
            graceTimer = setTimeout(finish, grace);
            graceTimer.unref?.();
          }
        } catch (error) {
          failures.push(`${hostOf(url)}：${shortError(error)}`);
        } finally {
          left -= 1;
          if (!left) finish();
        }
      })();
    }
  });
}

function shortError(error) {
  const text = String(error?.message || error || '');
  if (/aborted|timeout|TimeoutError/i.test(text)) return '超时';
  if (/ENOTFOUND|ERR_NAME|fetch failed|ECONNREFUSED/i.test(text)) return '连不上';
  if (/HTTP 404/.test(text)) return '404 不存在';
  if (/HTTP 5\d\d/.test(text)) return '服务器错误';
  return text.split(/[\r\n]/)[0].slice(0, 60) || '未知错误';
}

/**
 * 查最新版。**两条通道同时问**（仓库清单 + GitHub Releases），取版本号更高的那条。
 *
 *By leewheel 2026年11月12日 为什么不再“谁先回谁说了算”（这是玩家「启动器有新版却不提示」的根因）：
 *  jsDelivr 是 CDN，`@main` 分支内容会被压进边缘缓存（最长十几小时）。于是会出现两种坏情况：
 *   ① 缓存里正好是玩家手上那个版本  → 判成「已是最新」，界面上什么提示都没有，只能干等缓存过期；
 *   ② 缓存里是中间某个旧版本        → 把玩家引去下已过期的包。
 *  清单只有几十字节、GitHub API 也快，两条一起问几乎没有额外代价，但能保证**看到的是真的最新版**。
 *  任一通道挂掉仍按原样容错（另一条的结果照用），两条全挂才抛 error.tried 交给上层静默处理。
 */
async function check({ currentVersion, repo, branch = 'main', mirrors = DEFAULT_MIRRORS, fetchImpl = fetch, signal } = {}) {
  const target = repoOf(repo);
  const tried = [];
  const manifestP = fromManifest({ repo: target, branch, fetchImpl, signal })
    .then(info => ({ kind: 'manifest', info }))
    .catch(error => ({ kind: 'manifest', error }));
  const apiP = fromGithubApi({ repo: target, mirrors, fetchImpl, signal })
    .then(info => ({ kind: 'api', info }))
    .catch(error => ({ kind: 'api', error }));
  const [manifest, api] = await Promise.all([
    orTimeout(manifestP, CHANNEL_WINDOW),
    orTimeout(apiP, CHANNEL_WINDOW),
  ]);
  for (const row of [manifest, api]) {
    const label = row.kind === 'manifest' ? '清单' : 'API';
    tried.push(row.info ? `${label}：${row.info.version}` : `${label}：${row.timeout ? '超时' : shortError(row.error)}`);
  }
  const found = [manifest, api].filter(row => row.info);
  if (!found.length) {
    const error = new Error(`查不到启动器的发布信息（${tried.join('；')}）`);
    error.tried = tried;
    throw error;
  }
  // 版本高的优先；版本一样时挑“带 sha256、带下载地址”的那条（下载与校验更有底）
  found.sort((a, b) => compareVersions(b.info.version, a.info.version) || downloadScore(b.info) - downloadScore(a.info));
  const latest = found[0].info;
  const current = cleanVersion(currentVersion) || String(currentVersion || '');
  return { newer: isNewer(latest.version, current), current, latest, source: latest.source, tried };
}

// 版本相同时用来挑“更好用”的那条记录：能校验（sha256）> 能直连下载
function downloadScore(info) {
  return (info?.sha256 ? 4 : 0) + (info?.url ? 2 : 0) + (Array.isArray(info?.urls) && info.urls.length ? 1 : 0);
}

// 给一条通道加“超时即放弃”：慢的那条不能把整次检查拖死，另一条的结果照样能用
function orTimeout(promise, ms) {
  let timer = null;
  const timeout = new Promise(resolve => {
    timer = setTimeout(() => resolve({ timeout: true }), ms);
    timer.unref?.();
  });
  return Promise.race([promise, timeout]).then(row => row || { timeout: true }).finally(() => { if (timer) clearTimeout(timer); });
}

// ---------------------------------------------------------------- 下载

//By leewheel 2026年11月9日 带断点续传的下载器。
// 国内下 375MB 经常中途断：以前整段重来，玩家每次都从 0% 开始看着像死循环。
// 现在保留 .part，换源也接着已有的字节续（GitHub 与主流镜像都支持 Range）。
//By leewheel 2026年11月12日 首字节等 12 秒（原 30 秒）：一个源根本不通时没必要让界面干等半分多钟，
// 排在前面的源是测过速的，真能下的不会这么久连第一块数据都拿不到。
async function downloadOnce(url, target, { fetchImpl, onProgress = () => {}, signal, timeout = 12000, expectedSize = 0 } = {}) {
  let have = 0;
  try { have = (await fsp.stat(target)).size; } catch { have = 0; }
  //By leewheel 2026年11月30日 全新下载且包够大 → 交给 release-update 的分段实现。
  // 它内部会先探一次 Range（1 字节），支持就 4 段并发、不支持就自己退回单连接，
  // 分段失败也会清掉半成品再走单连接 —— 这里只需要把期望大小传进去。
  // 有半截 .part（have > 0）时不走这条：续传已经是最省的，重新分段等于把已下的扔掉。
  if (have === 0 && Number(expectedSize) >= 64 * 1024 * 1024 && downloadOnceSegmented) {
    return downloadOnceSegmented(url, target, { fetchImpl, onProgress, signal, timeout, expectedSize });
  }
  let lastActivity = Date.now();
  let gotBytes = false;
  const controller = new AbortController();
  const cancel = () => { try { controller.abort(); } catch { /* 已取消 */ } };
  if (signal) {
    if (signal.aborted) cancel();
    else signal.addEventListener('abort', cancel, { once: true });
  }
  // 看门狗：还没收到数据 30 秒、已经收到数据 60 秒没有新字节 → 放弃这个源换下一个
  const watchdog = setInterval(() => {
    if (Date.now() - lastActivity > (gotBytes ? 60000 : timeout)) cancel();
  }, 2000);
  if (typeof watchdog.unref === 'function') watchdog.unref();

  let response;
  try {
    const headers = { 'User-Agent': USER_AGENT };
    if (have > 0) headers.Range = `bytes=${have}-`;
    response = await fetchImpl(url, { redirect: 'follow', headers, signal: controller.signal });
  } catch (error) {
    clearInterval(watchdog);
    signal?.removeEventListener?.('abort', cancel);
    throw error;
  }
  try {
    // 416 = 我们要的那段已经在文件末尾了（之前下完过），当成“已完整”，交给 sha256 判真假
    if (response.status === 416 && have > 0) return { file: target, size: have, resumed: true };
    if (!response.ok) throw new Error(`HTTP ${response.status}`);
    // 206 = 续传成功；200 = 这个源不支持 Range（或本来就没有 .part），从头写
    const resumed = response.status === 206;
    if (!resumed && have > 0) { try { await fsp.rm(target, { force: true }); } catch { /* 删不掉就覆盖写 */ } }
    const start = resumed ? have : 0;
    const total = (Number(response.headers.get('content-length')) || 0) + start;
    let done = start;
    const file = fs.createWriteStream(target, { flags: resumed ? 'a' : 'w' });
    // 写盘失败（磁盘满、只读目录、杀软占用）没有 error 监听就是主进程未捕获异常
    let streamError = null;
    file.on('error', error => { streamError = error; });
    const write = async chunk => {
      if (streamError) throw streamError;
      if (!file.write(chunk)) await once(file, 'drain');
    };
    let lastReport = 0;
    const report = () => {
      const stamp = Date.now();
      if (stamp - lastReport >= 150 || (total && done >= total)) { lastReport = stamp; onProgress(done, total); }
    };
    try {
      if (response.body && typeof response.body.getReader === 'function') {
        const reader = response.body.getReader();
        for (;;) {
          const { done: finished, value } = await reader.read();
          if (finished) break;
          const chunk = Buffer.from(value);
          done += chunk.length;
          gotBytes = true;
          lastActivity = Date.now();
          await write(chunk);
          report();
        }
      } else {
        const buffer = Buffer.from(await response.arrayBuffer());
        done += buffer.length;
        await write(buffer);
        onProgress(done, total || done);
      }
    } finally {
      try { await new Promise(resolve => file.end(() => resolve())); } catch { /* 见 streamError */ }
      if (streamError) throw streamError;
    }
    onProgress(done, total || done);
    if (total && done < total) throw new Error(`下载不完整：${done}/${total} 字节`);
    return { file: target, size: done, resumed };
  } finally {
    clearInterval(watchdog);
    signal?.removeEventListener?.('abort', cancel);
  }
}

async function sha256File(file) {
  const hash = crypto.createHash('sha256');
  for await (const chunk of fs.createReadStream(file)) hash.update(chunk);
  return hash.digest('hex');
}

async function looksLikeExe(file) {
  let handle = null;
  try {
    handle = await fsp.open(file, 'r');
    const head = Buffer.alloc(2);
    const { bytesRead } = await handle.read(head, 0, 2, 0);
    return bytesRead === 2 && head[0] === 0x4d && head[1] === 0x5a; // 'MZ'
  } catch { return false; } finally { if (handle) await handle.close().catch(() => {}); }
}

/**
 *By leewheel 2026年11月12日 给一个下载地址做“测速”：只取前 128KB，量首字节延迟与速度。
 * 判据和下载一样严：前两个字节必须是 MZ（镜像挂了常回 200 + HTML 错误页，光看状态码会把错误页当成功）。
 */
async function probeSource(url, { fetchImpl = fetch, signal, bytes = 131072, timeout = 7000 } = {}) {
  const started = Date.now();
  const controller = new AbortController();
  const stop = () => { try { controller.abort(); } catch { /* 已停 */ } };
  if (signal) {
    if (signal.aborted) stop();
    else signal.addEventListener('abort', stop, { once: true });
  }
  const timer = setTimeout(stop, timeout);
  timer.unref?.();
  try {
    const response = await fetchImpl(url, {
      redirect: 'follow',
      headers: { 'User-Agent': USER_AGENT, Range: `bytes=0-${bytes - 1}` },
      signal: controller.signal,
    });
    if (!response.ok && response.status !== 206) throw new Error(`HTTP ${response.status}`);
    const firstByteMs = Date.now() - started;
    let got = 0;
    let head = Buffer.alloc(0);
    if (response.body && typeof response.body.getReader === 'function') {
      const reader = response.body.getReader();
      for (;;) {
        const { done, value } = await reader.read();
        if (done) break;
        const chunk = Buffer.from(value || []);
        if (head.length < 2) head = Buffer.concat([head, chunk.subarray(0, 2 - head.length)]);
        got += chunk.length;
        if (got >= bytes) break;
      }
      await reader.cancel().catch(() => {});
    } else {
      const buffer = Buffer.from(await response.arrayBuffer());
      got = buffer.length;
      head = buffer.subarray(0, 2);
    }
    if (!(head.length >= 2 && head[0] === 0x4d && head[1] === 0x5a)) throw new Error('返回的不是 exe（镜像错误页）');
    const spent = Math.max(1, Date.now() - started);
    return { url, ok: true, kbps: Math.round((got / 1024) * 1000 / spent), firstByteMs };
  } catch (error) {
    return { url, ok: false, error: shortError(error) };
  } finally {
    clearTimeout(timer);
    signal?.removeEventListener?.('abort', stop);
  }
}

/**
 * 并发测速后给出下载顺序：能用的按实测速度从快到慢，挂掉的排在后面（探测超时也可能是偶然，仍给一次机会），
 * 超出探测名额的地址原样排在最后。这样“开代理直连 GitHub 很快”的场景不会再排在几个死镜像后面干等。
 *By leewheel 2026年12月3日 两条并发纪律：
 *  ① 同时探的源有上限（默认 8）：几十条连接一起撒会把带宽和系统代理打爆，测出来的速度全是假的；
 *  ② **先到先收**：第一个源成功后最多再等 `grace` 毫秒就返回，不等最慢那条把 7 秒超时耗满
 *     （老大实弹：界面停在“正在挑选最快的下载源…”整整七八秒，就是这么来的）。
 *     没赶上测速的源不算死，原样排在最后，下载阶段还会试。
 */
async function rankSources(urls, { fetchImpl = fetch, signal, limit = 12, concurrency = 8, grace = 3000, hard = 6000 } = {}) {
  const head = urls.slice(0, limit);
  const tail = urls.slice(limit);
  const probes = new Array(head.length);
  let cursor = 0;
  let closed = false;
  let graceTimer = null;
  let resolveDone = null;
  const local = new AbortController();
  const relayAbort = () => { try { local.abort(); } catch { /* 已取消 */ } };
  if (signal) {
    if (signal.aborted) relayAbort();
    else signal.addEventListener('abort', relayAbort, { once: true });
  }
  const done = new Promise(resolve => { resolveDone = resolve; });
  const close = () => {
    if (closed) return;
    closed = true;
    clearTimeout(graceTimer);
    clearTimeout(hardTimer);
    relayAbort();          // 还没探完的别再占着带宽跟下载抢
    resolveDone();
  };
  const hardTimer = setTimeout(close, hard);
  hardTimer.unref?.();
  const worker = async () => {
    for (;;) {
      if (closed) return;
      const index = cursor;
      cursor += 1;
      if (index >= head.length) return;
      const row = await probeSource(head[index], { fetchImpl, signal: local.signal });
      if (closed) return;
      probes[index] = row;
      if (row.ok && !graceTimer) {
        graceTimer = setTimeout(close, grace);
        graceTimer.unref?.();
      }
    }
  };
  Promise.all(Array.from({ length: Math.max(1, Math.min(concurrency, head.length)) }, worker)).then(close);
  await done;
  signal?.removeEventListener?.('abort', relayAbort);
  const known = probes.filter(Boolean);
  //By leewheel 2026年12月3日 排序依据改成**首字节延迟**，不再拿 128KB 的 KB/s 当真：
  // 实测 gh-proxy 探 128KB 只有 300~800 KB/s 的“测速值”，实际 4 段并发下能跑到 11 MB/s。
  // 探头太小，连接建立时间和预热占大头，按它排会把真正最快的源排到后面去。
  // 首字节快 = 线路通、镜像响应快，这才是能反映实际下载体验的指标。
  const good = known.filter(row => row.ok).sort((a, b) => a.firstByteMs - b.firstByteMs || b.kbps - a.kbps);
  const dead = known.filter(row => !row.ok);
  const missed = head.filter((url, index) => !probes[index]);
  return {
    probes: known,
    good: good.map(row => row.url),
    order: [...good.map(row => row.url), ...dead.map(row => row.url), ...missed, ...tail],
    fastest: good[0] || null,
  };
}

/**
 * 下载并校验新版启动器。目标文件是 <dir>\CoA-Launcher-<版本>.exe，旁边留 .part 支持续传。
 * 返回 { file, size, sha256, resumedFrom }
 */
async function download(info, { dir, onProgress = () => {}, onSource = () => {}, signal, mirrors = DEFAULT_MIRRORS, fetchImpl = fetch } = {}) {
  if (!info?.version) throw new Error('没有可下载的版本信息');
  await fsp.mkdir(dir, { recursive: true });
  const name = `CoA-Launcher-${info.version}.exe`;
  const target = path.join(dir, name);
  const part = `${target}.part`;

  // 已经下好过（同一个版本）：sha256 对得上就直接用，不再浪费流量
  if (await exists(target)) {
    const size = (await fsp.stat(target)).size;
    if ((!info.size || size === info.size) && (!info.sha256 || (await sha256File(target)) === info.sha256)) {
      return { file: target, size, sha256: info.sha256 || '', cached: true };
    }
    await fsp.rm(target, { force: true }).catch(() => {});
  }

  //By leewheel 2026年11月9日 info 可能给一个地址（GitHub API 通道就是原始资产地址），
  // 也可能给一组地址（清单通道不知道 tag 怎么写的，拼了几种写法）。每组地址都过一遍镜像反代。
  const seeds = Array.isArray(info.urls) && info.urls.length ? info.urls.filter(Boolean) : info.url ? [info.url] : [];
  const urls = [];
  for (const seed of seeds) {
    for (const candidate of mirrorCandidates(seed, mirrors)) if (!urls.includes(candidate)) urls.push(candidate);
  }
  if (!urls.length) throw new Error('这个版本没有下载地址');
  const expectedSize = Number(info.size) || 0;

  //By leewheel 2026年12月3日 只把「主力候选」拿去测速：最可信那种写法（COA-LAUNCHER-<版本>）的前 4 个镜像 + 直连，
  // 再补上其余 tag 写法的「第一个镜像 + 直连」（latest 那条最常见能通，必须留）。
  // 老代码把 3 种写法 × 11 个镜像全展开 = 33 个源，测速只覆盖前 10 个，剩下 23 个在下载阶段
  // 逐个等 12 秒无响应超时 → 界面一动不动好几分钟（老大 2026-12-03 实弹截图就是这个）。
  const primary = [];
  const add = url => { if (url && !primary.includes(url)) primary.push(url); };
  const firstSeed = mirrorCandidates(seeds[0], mirrors);
  for (const candidate of firstSeed.slice(0, 4)) add(candidate);
  add(firstSeed[firstSeed.length - 1]);
  for (const seed of seeds.slice(1)) {
    const candidates = mirrorCandidates(seed, mirrors);
    add(candidates[0]);
    add(candidates[candidates.length - 1]);
  }
  //By leewheel 2026年11月12日 先花两三秒**并发测速**，再按实测速度下。
  // 所有主力候选同时探 128KB：能用的按速度排前面，挂掉的直接不试 —— 谁快用谁，跟顺序无关。
  const ranked = await rankSources(primary, { fetchImpl, signal });
  const failures = [];
  let lastSize = 0;

  // 下载成功后的统一判决：体积 → PE 头 → sha256，全过才改名落位
  const finish = async source => {
    const size = (await fsp.stat(part)).size;
    lastSize = size;
    // 体积先判（便宜），再算 sha256（贵）
    if (info.size && size !== info.size) throw new Error(`体积不对：${size}/${info.size} 字节`);
    if (!(await looksLikeExe(part))) throw new Error('下载到的不是 exe（镜像返回了错误页）');
    if (info.sha256) {
      const actual = await sha256File(part);
      if (actual !== info.sha256) throw new Error(`sha256 不匹配（${actual.slice(0, 12)}…）`);
    }
    await fsp.rename(part, target);
    return { file: target, size, sha256: info.sha256 || '', source };
  };

  //By leewheel 2026年12月3日 只用**一个**可用源，在它上面开 4 段并发（downloadOnce 内部做）。
  // 试过多源分片（4 个镜像各 1 段）：木桶效应严重，最慢那个镜像（实测 30 KB/s）直接把整体拖到
  // 285 KB/s，比单源 4 段的 11 MB/s 慢 20 多倍。所以「并发」指的是同一源上的 4 段并发，不是多源。
  const queue = [];
  const queued = new Set();
  const push = (url, timeout) => { if (url && !queued.has(url)) { queued.add(url); queue.push({ url, timeout }); } };
  for (const url of ranked.good) push(url, 12000);
  for (const row of ranked.probes) if (!row.ok) push(row.url, 4000);
  for (const url of urls) push(url, 6000);
  for (let index = 0; index < queue.length; index += 1) {
    const item = queue[index];
    if (signal?.aborted) throw new Error('已取消');
    const host = hostOf(item.url);
    onSource({ phase: 'try', index: index + 1, total: queue.length, host, url: item.url });
    try {
      //By leewheel 2026年11月30日 info.size 透传：全新下载时据此判断够不够大、要不要开分段并发
      const result = await downloadOnce(item.url, part, { fetchImpl, signal, onProgress, expectedSize, timeout: item.timeout });
      lastSize = result.size;
      const done = await finish(item.url);
      return { ...done, resumed: result.resumed };
    } catch (error) {
      if (signal?.aborted) throw new Error('已取消');
      const reason = shortError(error);
      failures.push(`${host}：${reason}`);
      onSource({ phase: 'fail', index: index + 1, total: queue.length, host, url: item.url, reason });
      // 半截文件留着给下一个源续传；但如果是对端内容坏了（非 exe / sha 不符），删掉重来
      if (/不是 exe|sha256 不匹配|体积不对/.test(String(error.message))) await fsp.rm(part, { force: true }).catch(() => {});
    }
  }
  const detail = failures.length > 4 ? [...failures.slice(0, 4), `等 ${failures.length} 个源`].join('；') : failures.join('；');
  //By leewheel 2026年11月12日 失败时把测速结果一起说清楚：玩家/老大一眼能看出是“全挂了”还是“某几个慢”。
  const probeLine = ranked.probes.length
    ? `；探测 ${ranked.probes.length} 个源，可用 ${ranked.good.length} 个${ranked.fastest ? `（响应最快 ${ranked.fastest.firstByteMs}ms，${hostOf(ranked.fastest.url)}）` : ''}`
    : '';
  const error = new Error(`下载失败，所有源都不可用（${detail}）${probeLine}${lastSize ? `；已下载 ${Math.round(lastSize / 1048576)} MB，重试会接着下` : ''}`);
  error.failures = failures;
  error.probes = ranked.probes;
  throw error;
}

async function exists(file) {
  try { await fsp.access(file); return true; } catch { return false; }
}

//By leewheel 2026年12月3日 下载缓存只留最近 2 个版本（老大明确要求）。
// <启动器目录>\Update\launcher 里每个包都近 395 MB，更新三次就是 1.2 GB，玩家硬盘顶不住；
// 但也不能全清：留着最近两个，玩家回滚 / 重装 / 断网时还能直接用，不用再下一遍。
const DOWNLOAD_KEEP = 2;
// 只认自己写出来的文件名，别的一律不碰（玩家自己放进来的东西不许删）
const DOWNLOAD_FILE_RE = /^CoA-Launcher-(\d+\.\d+\.\d+)\.exe(\.part)?$/;

/**
 * 清理下载缓存：按版本号从新到旧保留 keep 个完整包，其余完整包与半截 .part 全部删掉。
 * protect 里的文件（正在下 / 正在装的）一定不删。
 * 任何删除失败都只跳过，不抛错 —— 缓存清理失败绝不能挡住更新本身。
 */
async function pruneDownloads(dir, { keep = DOWNLOAD_KEEP, protect = [] } = {}) {
  if (!dir) return { kept: [], removed: [] };
  const keepLimit = Math.max(1, Number(keep) || DOWNLOAD_KEEP);
  const guard = new Set(protect.filter(Boolean).map(item => path.basename(String(item))));
  let names = [];
  try { names = await fsp.readdir(dir); } catch { return { kept: [], removed: [] }; }

  const rows = [];
  for (const name of names) {
    const match = DOWNLOAD_FILE_RE.exec(name);
    if (!match) continue;
    const version = cleanVersion(match[1]);
    if (!version) continue;
    let stat = null;
    try { stat = await fsp.stat(path.join(dir, name)); } catch { continue; }
    if (!stat.isFile()) continue;
    rows.push({ name, version, part: Boolean(match[2]), size: stat.size });
  }

  // 完整包按版本排序，前 keep 个留下；半截文件一律不留（除非被 protect 挡住）
  const complete = rows.filter(row => !row.part).sort((a, b) => compareVersions(b.version, a.version));
  const kept = new Set(complete.slice(0, keepLimit).map(row => row.name));
  const removed = [];
  for (const row of rows) {
    if (kept.has(row.name) || guard.has(row.name)) continue;
    try {
      await fsp.rm(path.join(dir, row.name), { force: true });
      removed.push({ name: row.name, size: row.size });
    } catch { /* 被占用（比如杀软正在扫）就跳过，下次启动再清 */ }
  }
  return { kept: [...kept], removed };
}

// ---------------------------------------------------------------- 落位与自替换

const STAGED_META = 'CoA启动器.new.json';

//By leewheel 2026年11月9日 把下好的 exe 复制成 <root>\CoA启动器.new.exe 并写元数据。
// 为什么要复制而不是直接下载到那个位置：下载中途断掉时不能留下“看起来就绪”的半截文件，
// 否则下次启动的自动替换会把启动器换成坏 exe（直接打不开）。复制前已经过 sha256 校验，安全。
async function stage({ root, file, version, sha256, size }) {
  const staged = path.join(root, 'CoA启动器.new.exe');
  await fsp.copyFile(file, staged);
  const stat = await fsp.stat(staged);
  if (size && stat.size !== size) throw new Error(`落位后的文件大小不对：${stat.size} != ${size}`);
  if (!(await looksLikeExe(staged))) throw new Error('落位后的文件不是有效的 exe');
  await fsp.writeFile(path.join(root, STAGED_META), JSON.stringify({ version, sha256, size: stat.size, at: new Date().toISOString() }, null, 2), 'utf8');
  return staged;
}

// 读已落位的新版信息（没有就返回 null）
function readStaged(root) {
  const metaFile = path.join(root, STAGED_META);
  const exeFile = path.join(root, 'CoA启动器.new.exe');
  try {
    const meta = JSON.parse(fs.readFileSync(metaFile, 'utf8'));
    const size = fs.statSync(exeFile).size;
    if (meta.size && size !== meta.size) return null; // 半截 / 被改过
    return { ...meta, exeFile, size };
  } catch { return null; }
}

function clearStaged(root) {
  for (const name of ['CoA启动器.new.exe', STAGED_META]) {
    try { fs.rmSync(path.join(root, name), { force: true }); } catch { /* 占用中 */ }
  }
}

module.exports = {
  DEFAULT_REPO, RELEASE_TITLE_PREFIX, DEFAULT_MIRRORS, JSDELIVR_HOSTS, STAGED_META,
  repoOf, cleanVersion, isNewer, check, download, sha256File, looksLikeExe,
  stage, readStaged, clearStaged, shortError,
  //By leewheel 2026年12月3日 下载缓存清理：最多留最近 2 个版本
  pruneDownloads, DOWNLOAD_KEEP,
  // 解析用的内部函数也导出：单测要逐条钉住“怎么认发布、怎么取版本、怎么找 sha256”
  pickRelease, versionFromRelease, sha256FromBody, assetOf, fromManifest, fromGithubApi,
  probeSource, rankSources,
};
