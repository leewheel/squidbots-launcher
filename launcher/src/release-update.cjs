'use strict';
//By leewheel 2026-11-03
// 服务端 / 客户端更新（Launch 数据来自 GitHub releases：leewheel/azerothcore-wotlk-coa）
//
// 一次更新的完整流程：
//   1. 读 GitHub releases（api.github.com）→ 最新 tag + 发布说明 + 资产列表；
//   2. 选资产：优先 CoA-Update-<版本>.zip；都能下载（走 electron 的 net.fetch，可带进度）；
//   3. 下载到 <exe 同级>\Update\<版本>\（临时目录，玩家可勾选更新完删除）；
//   4. 解压（Windows 自带 tar.exe，与项目其它地方一致）；
//   5. 按【更新包约定格式】归位（目录名大小写不敏感）：
//        server\**                     → <根>\Server\**
//        configs\**                    → <根>\Server\configs\**（覆盖，晚于 server\ 生效）
//        server\SQL\<库名>\*.sql        → 用项目自带 MySQL 导入【<库名>】这个库（按文件名排序）
//        client\**                     → <根>\Client\**（Ascension.exe / Extensions.dll / Data\*.mpq 都走这里）
//        client\data\dbc\<档名.mpq>\*.dbc       → 注入 Client\Data\<档名.mpq> 的 DBFilesClient\
//        client\data\dbc\<子目录>\<档名.mpq>\*.dbc → 注入 Client\Data\<子目录>\<档名.mpq>（如 enUS\speech-enUS.MPQ）
//        client\data\dbc\*.dbc（平铺）          → 按 dbc-map.json 或自动找含该表的档（老格式，兼容）
//        mpq\*.mpq（老格式）                     → 直接覆盖 Client\Data\
//   6. 记录版本号（.coa-launcher/update-history.json，只追加）与最后更新信息；
//      被覆盖的文件在 .coa-launcher/pre-update\ 留一份【单一】快照（每次更新前清空，不按日期堆）。
const fs = require('node:fs');
const fsp = require('node:fs/promises');
const path = require('node:path');
const { execFile, spawn } = require('node:child_process');
const { promisify } = require('node:util');
//By leewheel 2026年11月9日 写盘背压要等 'drain'，用 events.once 顺带把 'error' 一起接住
const { once } = require('node:events');
const mpq = require('./mpq-inject.cjs');
const { serverLayout } = require('./layout.cjs');

const exec = promisify(execFile);
const TAR = path.join(process.env.SystemRoot || 'C:\\Windows', 'System32', 'tar.exe');
const API = 'https://api.github.com/repos/leewheel/azerothcore-wotlk-coa/releases';
const HISTORY = '.coa-launcher/update-history.json';
const LAST = '.coa-launcher/last-update.json';
const SNAPSHOT = '.coa-launcher/pre-update';
const DATABASE = /^[A-Za-z0-9_]{1,64}$/;

// ---------------------------------------------------------------- 版本号
function parseVersion(text) {
  const match = /(\d+)(?:\.(\d+))?(?:\.(\d+))?(?:\.(\d+))?/.exec(String(text || ''));
  if (!match) return null;
  return [1, 2, 3, 4].map(i => Number(match[i] || 0));
}
function compareVersions(a, b) {
  const left = parseVersion(a) || [0, 0, 0, 0];
  const right = parseVersion(b) || [0, 0, 0, 0];
  for (let i = 0; i < 4; i++) if (left[i] !== right[i]) return left[i] > right[i] ? 1 : -1;
  return 0;
}

//By leewheel 2026年11月5日 老大问：“我的版本比 GitHub 高，为什么还提示更新？”
// 根因：本地版本来自 RELEASE.json 的 releaseId（coa-publish-20261103），GitHub 上是
// COA-Update-20261105——两套命名不能直接按数字比大小（20261103 < 20261105 只是日期，不代表内容旧）。
// 这里改成：① 都是 x.y.z 就按语义版本比；② 否则各取一个 20YYMMDD 日期比；
// ③ 只有一方能取到日期时才退回数字比较。本地日期 ≥ 远端日期 = 不提示更新。
//By leewheel 2026年11月8日 日期提取挪到 release-baseline.cjs（单一实现），
// 那边同时负责“整合包基线”的读写；这里只引用，避免同一套正则存在两份、改一处漏一处。
const { dateOf } = require('./release-baseline.cjs');
function isSemver(text) { return /^\s*v?\d+\.\d+(\.\d+)?([-.+].*)?$/.test(String(text || '')); }
function releaseIsNewer(latest, current) {
  if (!latest) return false;
  if (!current) return true;                         // 本地完全没记录：给玩家看一眼更新包是合理的
  if (String(latest) === String(current)) return false;
  if (isSemver(latest) && isSemver(current)) return compareVersions(latest, current) > 0;
  const left = dateOf(latest);
  const right = dateOf(current);
  if (left && right) return left > right;
  if (left && !right) return true;
  if (!left && right) return compareVersions(latest, current) > 0;
  return compareVersions(latest, current) > 0;
}
//By leewheel 2026年11月10日 版本号必须带得上日期 —— 这是**判定键**，不是展示文本。
// 实弹（老大 2026-11-10 当场截图退回）：11.10 那次发布把 GitHub 的 tag 写成 "COA-UPDATE"（不带日期），
// 真正的日期在 name（COA-UPDATE-20261110）里。旧实现“tag 优先”于是得到版本号 "COA-UPDATE"，
// 正好与更新历史里 11.07 / 11.08 那两条同名记录撞车 → 被当成“这一版装过了” → 队列为空 →
// 界面明明已经拉到 11.10 的更新包，却显示「已是最新」，连“开始更新”按钮都不给。
// 规则：tag → name → zip 资产名，取**第一个能解析出日期**的，并把日期统一规范成 20YYMMDD；
// 三者都没日期时用发布时间补一个；都没有才原样返回（此时只能靠人工看更新说明）。
const VERSION_DATE_SPLIT = /(20\d{2})\s*(?:[.\-_/年]\s*)?(\d{1,2})\s*[.\-_/月]\s*(\d{1,2})\s*日?/;
function normalizeVersion(text) {
  const raw = String(text || '').trim();
  if (!raw) return '';
  const compact = /(20\d{2})(\d{2})(\d{2})/.exec(raw);
  if (compact) {
    const month = Number(compact[2]); const day = Number(compact[3]);
    if (month >= 1 && month <= 12 && day >= 1 && day <= 31) {
      const ymd = `${compact[1]}${compact[2]}${compact[3]}`;
      return `${raw.slice(0, compact.index)}${ymd}${raw.slice(compact.index + 8)}`;
    }
  }
  const split = VERSION_DATE_SPLIT.exec(raw);
  if (!split) return raw;
  const ymd = `${split[1]}${String(split[2]).padStart(2, '0')}${String(split[3]).padStart(2, '0')}`;
  return `${raw.slice(0, split.index)}${ymd}${raw.slice(split.index + split[0].length)}`;
}
function versionOf(release) {
  const clean = text => String(text || '').replace(/\.zip$/i, '').replace(/^v/i, '').trim();
  const candidates = [
    release?.tag_name,
    release?.name,
    ...((release?.assets || []).map(asset => asset?.name)),
  ].map(clean).filter(Boolean);
  for (const text of candidates) if (dateOf(text)) return normalizeVersion(text);
  const fallback = candidates[0] || '';
  const stamp = dateOf(release?.published_at || release?.publishedAt);
  return fallback && stamp ? `${fallback}-${stamp}` : fallback;
}

//By leewheel 2026年11月10日 SQL 脚本必须按文件名里的**数字大小**排，不能按字典序。
// 实弹（2026-11-10 发布前核验发现）：11.10 包里有 78_…113_ 共 36 个脚本，字典序会把 100_…113_
// 全部排在 78_…99_ 前面 —— 于是 113（把 82 写坏的 4 条 spell_proc 归零）先跑、82 后跑又写回坏值，
// 玩家装完起服必刷 4 条 ERROR，而开发库是手工按编号灌的、根本看不出这个坑。
// 规则：拆成「数字段 / 文字段」交替比较，数字段按数值比、文字段按字符比（78 < 100，0 < rev）。
function naturalCompare(left, right) {
  const a = String(left).match(/\d+|\D+/g) || [];
  const b = String(right).match(/\d+|\D+/g) || [];
  const size = Math.min(a.length, b.length);
  for (let index = 0; index < size; index++) {
    const x = a[index]; const y = b[index];
    if (/^\d+$/.test(x) && /^\d+$/.test(y)) {
      const dx = Number(x); const dy = Number(y);
      if (dx !== dy) return dx < dy ? -1 : 1;
      continue;
    }
    const diff = x.localeCompare(y, 'en');
    if (diff) return diff < 0 ? -1 : 1;
  }
  return a.length - b.length;
}

// ---------------------------------------------------------------- GitHub
async function fetchJson(url, { fetchImpl, token = '', timeout = 20000 } = {}) {
  const headers = { Accept: 'application/vnd.github+json', 'User-Agent': 'CoA-Launcher' };
  if (token) headers.Authorization = `Bearer ${token}`;
  const response = await fetchImpl(url, { headers, signal: AbortSignal.timeout(timeout) });
  if (!response.ok) throw new Error(`GitHub 返回 ${response.status}${response.status === 403 ? '（可能是访问频率限制，请稍后再试）' : ''}`);
  return response.json();
}

// 最近若干个正式版本（不含草稿/预发布）
//By leewheel 2026年11月4日 api.github.com 在国内常被墙：允许 launcher.config.json 用 githubApi 指定一个可用地址
// （自建反代/镜像 API），没配置就走官方。下载镜像解决不了“查不到版本”这一步。
async function listReleases({ fetchImpl, token = '', perPage = 10, api = '' } = {}) {
  const base = String(api || API).replace(/\/+$/, '');
  const list = await fetchJson(`${base}?per_page=${Math.min(30, perPage)}`, { fetchImpl, token });
  return (Array.isArray(list) ? list : [])
    .filter(item => !item.draft && !item.prerelease)
    .map(item => ({
      version: versionOf(item),
      tag: String(item.tag_name || ''),
      name: String(item.name || item.tag_name || ''),
      notes: String(item.body || '').slice(0, 60000),
      publishedAt: String(item.published_at || ''),
      url: String(item.html_url || ''),
      assets: (item.assets || []).map(asset => ({
        name: String(asset.name || ''),
        size: Number(asset.size) || 0,
        url: String(asset.browser_download_url || ''),
      })),
    }));
}

// 选更新包：优先 CoA-Update-*.zip，其次任意 .zip
function pickAsset(release) {
  const assets = release?.assets || [];
  const preferred = assets.find(asset => /^coa-?update.*\.zip$/i.test(asset.name));
  if (preferred) return preferred;
  return assets.find(asset => /\.zip$/i.test(asset.name)) || null;
}

//By leewheel 2026-11-05 GitHub 补丁必须按发布顺序【依次】安装，不能只装最新一个
// GitHub API 返回的顺序是"最新在前"；这里翻成【旧 → 新】的安装顺序，并用更新历史跳过已装过的。
// 第一次运行（history 为空）→ 返回全部补丁；装过 7 个还缺 3 个 → 按旧到新只返回那 3 个。
// 没有 zip 更新包的 release 直接跳过（无从安装），同刻发布的按 API 顺序反转（API 里越靠后越旧）。
//By leewheel 2026年11月8日 判定依据换成“记录”，见 release-baseline.cjs 里的说明。
// 老实现拿 Server\worldserver.exe 的修改时间猜“内容已在包里”，会把纯 SQL 补丁误杀、
// 也会在链条中断后重试时吃掉后面的补丁 —— 老大判断得对：跳着装，最后必定跑不起来。
// 现在三条：① history 里记过的不装；② 没有 zip 的跳过；
//  ③ 补丁日期 **严格早于** 整合包基线日期才跳过（同日不跳，宁可多装一个也不漏装）。
// 基线（baseline）由调用方从 release-baseline.cjs 读出来传进来；取不到就传空 = 一个都不跳过。
//By leewheel 2026年11月10日 累积包（老大 2026-11-10 定：以后只发累积包，玩家只下最后一个）。
// 包里带着“从哪一版开始的内容我都有”，那它前面的补丁就不用再下、再装 —— 下载量与装机时间都省掉一大截，
// 而且少一层“链条中途断掉就永远半残”的风险。
// 声明方式（写进 GitHub Release 的说明里，一行就够，启动器读 body）：
//   累计基线: 20261107        也认 累计基线：2026.11.07 / cumulative: 20261107
// 老式全量包（资产名带 -full，如 CoA-Update-2026.11.08.11-full.zip）按“从最初就涵盖”处理，
// 这是它们在 2026-11-08 发布时就有的语义，不必再补标记。
const CUMULATIVE_RE = /(?:累计基线|cumulative)\s*[:：=]\s*(20\d{2})[.\-_/]?(\d{1,2})[.\-_/]?(\d{1,2})/i;
function coverageOf(release) {
  const matched = CUMULATIVE_RE.exec(String(release?.notes || ''));
  if (matched) return Number(`${matched[1]}${String(matched[2]).padStart(2, '0')}${String(matched[3]).padStart(2, '0')}`);
  const asset = pickAsset(release);
  if (asset && /(^|[-_.])full([-_.]|$)/i.test(String(asset.name || ''))) return 1; // 1 = 涵盖全部历史
  return 0;
}

//By leewheel 2026年11月30日 更新包指纹：文件名 + 字节数 + sha256 摘要。
// 老大要求：同一天、同一个 tag 重打包发出去的包，已装过的玩家也必须能再次发现更新。
// 只看 version/date 做不到（同 tag 同日期），必须靠内容指纹。
function assetKeyFromAsset(a) {
  if (!a) return '';
  const digest = String(a.digest || '').replace(/^sha256:/i, '');
  return [a.name || a.asset || '', a.size || 0, digest].join('|');
}
function assetKeyOf(release) {
  return assetKeyFromAsset(pickAsset(release));
}

//By leewheel 2026年11月20日 历史记录的「已装」判定：版本字符串或日期任一命中即算装过。
// 实弹（玩家反馈）：用本地包 CoA-Update-2026.11.19-full.zip 更新后仍提示有更新。
// 根因：本地包从文件名提取版本记成 2026.11.19，GitHub release 的 version 是 COA-UPDATE-20261119，
// 两套命名字符串对不上，done.has() 永远不中 → 刚装过的包又回到待装队列，横幅一直挂着。
// dateOf() 对两者都返回 20261119，用日期做等价桥梁即可；判定口径三处（队列/覆盖补记/强制队列）统一。
//By leewheel 2026年11月30日 增加「包指纹」维度：
//  ① 历史里只要有指纹（新记录），就以指纹为唯一判据 —— 同 tag 重打包必然指纹不同 → 一定提示更新；
//  ② 历史里全是老记录（没有指纹），才退回 version/date 判定，兼容升级上来的玩家。
function historyDone(history = []) {
  const versions = new Set();
  const dates = new Set();
  const keys = new Set();
  for (const item of (Array.isArray(history) ? history : [])) {
    const version = String(item?.version || '');
    if (version) {
      versions.add(version);
      const date = dateOf(version);
      if (date) dates.add(date);
    }
    if (item?.assetKey) keys.add(String(item.assetKey));
    // 老记录里可能只存了 asset / assetSize，也能拼出指纹（缺 sha256 时宽松匹配名字+大小）
    if (item?.asset && Number(item?.assetSize) > 0) keys.add(`${item.asset}|${item.assetSize}|`);
  }
  return {
    has(version, date, assetKey) {
      if (keys.size && assetKey) {
        if (keys.has(String(assetKey))) return true;
        // 历史缺 sha256 时退化成「同名同大小即算装过」
        const loose = String(assetKey).split('|').slice(0, 2).join('|') + '|';
        if (keys.has(loose)) return true;
        return false;
      }
      //By leewheel 20261206 历史里全是老记录（没有包指纹，11.30 之前装的）时，退回 version/date 判定：
      // ① 老玩家升级启动器后不会被要求把 500MB 的包再下一遍（那是每天都在更新的免费服，重复下载体验最差）；
      // ② 同 tag 同日重打包的识别只对**有指纹的新记录**生效，新装的一律带指纹，需求不丢；
      // ③ 真卡在坏包上的玩家走「强制更新」——queueUpTo 那条路目标版本一定重装，早有兜底。
      if (version && versions.has(String(version))) return true;
      return Boolean(date && dates.has(date));
    }
  };
}
//End By leewheel
function pendingReleases({ releases = [], history = [], current = '', baseline = '', limit = 30, respectCoverage = true } = {}) {
  const done = historyDone(history);
  const baseDate = dateOf(baseline);
  const ordered = releases
    .map((release, index) => ({ ...release, index }))
    .filter(release => {
      const version = String(release?.version || '');
      // 日期优先取发布时间（一定有），取不到再退版本号里的 20YYMMDD
      const patchDate = dateOf(release.publishedAt) || dateOf(version);
      //By leewheel 2026年11月20日 版本字符串或日期任一命中都算装过（兼容本地包 2026.11.19 vs GitHub COA-UPDATE-20261119）
      //By leewheel 2026年11月30日 再带上包指纹：同 tag 同日重打包，指纹变了就要提示更新
      if (!version || done.has(version, patchDate, assetKeyOf(release)) || !pickAsset(release)) return false;
      if (baseDate && patchDate && patchDate < baseDate) return false;
      //By leewheel 2026年11月8日 完全没有基线可比时（RELEASE.json 被删、也没跑过一次更新），
      // 才退回和“已安装版本/整合包版本”比。同样只在**严格更旧**时跳过：
      // 同一天发布的一律照装——多装一个是幂等的，漏装一个就是半残，方向不能搞反。
      if (!baseDate && current) {
        const currentDate = dateOf(current);
        if (currentDate && patchDate) { if (patchDate < currentDate) return false; }
        else if (!releaseIsNewer(version, current)) return false;
      }
      return true;
    })
    .sort((a, b) => {
      const left = Date.parse(a.publishedAt || '') || 0;
      const right = Date.parse(b.publishedAt || '') || 0;
      return left !== right ? left - right : b.index - a.index;
    });
  //By leewheel 2026年11月10日 攒完顺序再砍覆盖率（在 slice 之前砍：砍完可能一个都不剩，不该被 limit 提前截断）。
  // 取**最靠后**那个带覆盖声明的包：它包含前面所有内容，前面的就不必再下。
  // 只砍“日期 ≤ 声明基线”的，比它新的（比如它之后又发的小补丁）照装，不越权。
  let list = ordered;
  if (respectCoverage) {
    let coverAt = -1;
    for (let index = ordered.length - 1; index >= 0; index--) {
      if (coverageOf(ordered[index])) { coverAt = index; break; }
    }
    if (coverAt > 0) {
      const cover = coverageOf(ordered[coverAt]);
      // 只砍“被这一包涵盖”的：日期 ≥ 声明基线（且排在它前面，自然都 ≤ 它自己的日期）。
      // 比声明基线还老的（比如玩家没打过的那批老补丁，累积包里根本没带）一律保留，不能吞。
      const covered = ordered.filter((release, index) => {
        if (index >= coverAt) return false;
        if (cover === 1) return true;
        const patchDate = dateOf(release.publishedAt) || dateOf(release.version);
        return Boolean(patchDate && patchDate >= cover);
      });
      const drop = new Set(covered.map(item => String(item.version || '')));
      list = ordered.filter(release => !drop.has(String(release.version || '')));
    }
  }
  return list
    .slice(0, Math.max(1, limit))
    .map(({ index, ...release }) => ({
      version: String(release.version || ''), tag: String(release.tag || ''), name: String(release.name || ''),
      notes: String(release.notes || ''), publishedAt: String(release.publishedAt || ''), url: String(release.url || ''),
      asset: pickAsset(release),
    }));
}

//By leewheel 2026年11月10日 界面上要能看出“这一版已经被后来的累积包包含”。
// 输入一整串版本，输出 { 被覆盖的版本: 覆盖它的那个累积包版本 }。
// 纯计算、不读历史也不发请求：只回答“如果我现在装最新的累积包，这些老包还会不会被单独下”。
// 判定与 pendingReleases 完全同一套（coverageOf + 日期 ≤ 声明基线），保证界面与队列不会各说一套。
function coverageMap({ releases = [] } = {}) {
  const pool = (Array.isArray(releases) ? releases : [])
    .filter(release => release && String(release.version || '') && pickAsset(release))
    .map(release => ({
      version: String(release.version || ''),
      date: dateOf(release.publishedAt) || dateOf(release.version),
      cover: coverageOf(release),
    }))
    .sort((a, b) => a.date - b.date);
  const out = {};
  let coverAt = -1;
  for (let index = 0; index < pool.length; index++) if (pool[index].cover) coverAt = index;
  if (coverAt < 0) return out;
  const cover = pool[coverAt];
  for (const item of pool) {
    if (item.version === cover.version) continue;
    if (item.date > cover.date) continue; // 比累积包新的不算被它包含
    if (cover.cover === 1 ? true : Boolean(item.date && item.date >= cover.cover)) out[item.version] = cover.version;
  }
  return out;
}
//By leewheel 2026年11月8日 被基线覆盖、但 history 里还没记的补丁：一次性补记成 origin=baseline。
// 为什么要记：基线的来源（RELEASE.json）会随下一个整合包变，历史记录才是稳定档；
// 记过之后 done 命中，永远不用再算，界面的“更新记录”也能看见“这一版整合包已自带”。
function baselineCovered({ releases = [], history = [], baseline = '' } = {}) {
  const done = historyDone(history);
  const baseDate = dateOf(baseline);
  if (!baseDate) return [];
  return releases
    .filter(release => {
      const version = String(release?.version || '');
      const patchDate = dateOf(release.publishedAt) || dateOf(version);
      //By leewheel 2026年11月20日 与 pendingReleases 同一口径：本地包日期写法也算装过，不重复补记
      if (!version || done.has(version, patchDate, assetKeyOf(release)) || !pickAsset(release)) return false;
      return Boolean(patchDate && patchDate < baseDate);
    })
    .map(release => ({ version: String(release.version || ''), asset: pickAsset(release) }));
}
//End By leewheel

//By leewheel 2026年11月8日 「强制更新：装到某一版为止」的队列计算（抽出来是为了能单测）。
// 语义（“强制”不能被跳过机制破坏）：
//   ① 目标那一版**一定重装**，哪怕历史里记着装过 —— 强制更新就是用来修坏文件的；
//   ② 目标之前的补丁只补没装过的；
//   ③ 比目标新的不动。
// 返回的 queue 顺序始终是【旧 → 新】，绝不出现“只装中间某一个”的情况。
// targetVersion 为空 = 取最新一版。
function queueUpTo({ releases = [], history = [], targetVersion = '', limit = 30 } = {}) {
  const done = historyDone(history);
  //By leewheel 2026年11月10日 「装最新」时要认累积包（只装最后一个）；只有玩家**明确点名**某个旧版本时
  // 才退回老语义（把它的前置也补上）—— 强制装旧版是修坏文件用的，不能被覆盖率吞掉。
  const all = pendingReleases({ releases, history: [], current: '', baseline: '', limit, respectCoverage: !targetVersion })
    .map(item => ({ ...item, date: dateOf(item.publishedAt) || dateOf(item.version) }));
  if (!all.length) return { queue: [], target: null, isFull: false, reason: '没有带 zip 更新包的版本' };
  const target = targetVersion ? all.find(item => item.version === targetVersion) : all[all.length - 1];
  if (!target) return { queue: [], target: null, isFull: false, reason: `找不到版本 ${targetVersion}，或者它没有 zip 更新包` };
  const isFull = /(^|[-_.])full([-_.]|$)/i.test(String(target.asset?.name || ''));
  const queue = all.filter(item => {
    if (target.date && item.date && item.date > target.date) return false;
    if (item.version === target.version) return true;
    //By leewheel 2026年11月20日 目标之前的补丁用版本+日期双键判定，本地包日期写法也算装过
    return !done.has(item.version, item.date);
  });
  return { queue, target, isFull, reason: '' };
}
//End By leewheel
// 已安装版本：读历史记录里最后一条「真正装过的」（基线补记的条目不算）
//By leewheel 2026年11月8日 基线补记（origin=baseline）只是“这一版整合包已自带”的存档，
// 不代表玩家装过；拿它当“已安装版本”会让主页版本号跳回旧值。
async function installedVersion(root) {
  try {
    const history = JSON.parse(await fsp.readFile(path.join(root, HISTORY), 'utf8'));
    const list = (Array.isArray(history) ? history : []).filter(item => item && item.origin !== 'baseline');
    return list.length ? String(list[list.length - 1].version || '') : '';
  } catch { return ''; }
}
async function readHistory(root) {
  try {
    const history = JSON.parse(await fsp.readFile(path.join(root, HISTORY), 'utf8'));
    return Array.isArray(history) ? history : [];
  } catch { return []; }
}
async function recordVersion(root, entry) {
  const history = await readHistory(root);
  history.push({ ...entry, at: new Date().toISOString() });
  const file = path.join(root, HISTORY);
  await fsp.mkdir(path.dirname(file), { recursive: true });
  await fsp.writeFile(file, JSON.stringify(history.slice(-200), null, 2));
  await fsp.writeFile(path.join(root, LAST), JSON.stringify(entry, null, 2));
  return history;
}
//By leewheel 2026年11月8日 基线补记：只往 history 追加，不动 last-update.json（那才是“装了哪一版”）。
// 目的：整合包自带的老补丁记成“已有”，之后不再反复算；RELEASE.json 哪天被改写也不会把补丁全捞回来重装。
async function recordBaselineVersions(root, items = []) {
  if (!items.length) return;
  const history = await readHistory(root);
  const done = new Set(history.map(item => String(item?.version || '')));
  for (const item of items) {
    const version = String(item?.version || '');
    if (!version || done.has(version)) continue;
    history.push({
      version, tag: String(item.tag || version),
      asset: String(item.asset || '(整合包已自带)'),
      origin: 'baseline', at: new Date().toISOString(),
    });
    done.add(version);
  }
  const file = path.join(root, HISTORY);
  await fsp.mkdir(path.dirname(file), { recursive: true });
  await fsp.writeFile(file, JSON.stringify(history.slice(-200), null, 2));
}

// ---------------------------------------------------------------- 下载 / 解压
//By leewheel 2026年11月4日 老大要求：下载优先走国内镜像，GitHub 原地址排最后。
// 镜像只要在 GitHub 资源地址前拼一个前缀即可（ghproxy 系都是这个规则）；列表可以在 launcher.config.json
// 的 downloadMirrors 里改，留空 "" 表示直连（最后兜底用）。
const DEFAULT_MIRRORS = [
  //By leewheel 2026年11月6日 实测过能用的前缀代理（2026-11-06 用真实资产测速：gh-proxy 101KB/s、ghfast 39KB/s、geekertao 36KB/s）：
  'https://gh-proxy.com/',
  'https://ghfast.top/',
  'https://ghfile.geekertao.top/',
  // 其余前缀代理保留做兜底（有时超时，网络好时会恢复）
  'https://ghproxy.net/',
  'https://github.moeyy.xyz/',
  'https://hub.gitmirror.com/',
  'https://ghproxy.cc/',
  'https://gh.llkk.cc/',
  //By leewheel 2026年11月6日 清华 / 阿里只能镜像**白名单仓库**（我们的仓库不在名单里，实测固定 404），
  // 放最后：万一哪天进白名单就能用；测速里会把它们的 404 标成“该镜像不收录本仓库”，不误导玩家。
  'https://mirrors.tuna.tsinghua.edu.cn/github-release/{owner}/{repo}/{tag}/{asset}',
  'https://mirrors.aliyun.com/github-release/{owner}/{repo}/{tag}/{asset}',
];
// 这些整站镜像只收白名单仓库，404 属于“不支持”，不是“坏了”
const CURATED_MIRRORS = ['mirrors.tuna.tsinghua.edu.cn', 'mirrors.aliyun.com'];

//By leewheel 2026年11月6日 把探测失败原因翻成玩家能懂的话（界面直接用）
function describeProbeFailure(url, error) {
  const host = (() => { try { return new URL(url).host; } catch { return url; } })();
  const text = String(error || '');
  if (CURATED_MIRRORS.some(item => host.includes(item)) && /404/.test(text)) return '该镜像只收录指定仓库（不含本仓库）';
  if (/404/.test(text)) return '文件不存在（版本可能还没上传）';
  if (/aborted|timeout/i.test(text)) return '超时';
  if (/ENOTFOUND|ERR_NAME|fetch failed/i.test(text)) return '域名解析失败 / 连不上';
  if (/不是 zip/.test(text)) return '返回的不是文件（镜像错误页）';
  return text.slice(0, 60) || '不可用';
}

//By leewheel 2026年11月6日 解析 GitHub release 资产地址，供整站镜像套模板用
function parseReleaseUrl(url) {
  const match = /^https?:\/\/github\.com\/([^/]+)\/([^/]+)\/releases\/download\/([^/]+)\/(.+)$/i.exec(String(url || ''));
  if (!match) return null;
  return { owner: match[1], repo: match[2], tag: match[3], asset: match[4] };
}

// 生成尝试顺序：镜像（去重、去掉空值）→ GitHub 原地址。已经是 GitHub 直连地址才放最后。
function mirrorCandidates(url, mirrors = DEFAULT_MIRRORS) {
  const list = [];
  const release = parseReleaseUrl(url);
  const usable = (Array.isArray(mirrors) ? mirrors : DEFAULT_MIRRORS).map(item => String(item || '').trim());
  for (const entry of usable) {
    if (!entry) continue;
    let candidate;
    if (entry.includes('{owner}')) {
      // 整站镜像：没有 tag/asset 信息（比如镜像地址不是 release 资产）就跳过
      if (!release) continue;
      candidate = entry
        .replace('{owner}', release.owner)
        .replace('{repo}', release.repo)
        .replace('{tag}', release.tag)
        .replace('{asset}', release.asset);
    } else {
      candidate = `${entry}${url}`;
    }
    if (!list.includes(candidate)) list.push(candidate);
  }
  if (!list.includes(url)) list.push(url);
  return list;
}

//By leewheel 2026年11月9日 只读文件头两个字节判断是不是 zip（PK）：
// 用下载器自己的 fsp.open，不把整个包读进内存。
async function looksLikeZip(file) {
  let handle = null;
  try {
    handle = await fsp.open(file, 'r');
    const head = Buffer.alloc(4);
    const { bytesRead } = await handle.read(head, 0, 4, 0);
    return bytesRead >= 2 && head[0] === 0x50 && head[1] === 0x4B;
  } catch { return false; } finally { if (handle) await handle.close().catch(() => {}); }
}
// 出错信息里只要主机名；地址本身解析不了时也不能再抛一次（那会把真正的失败原因盖掉）
function hostOfUrl(value) { try { return new URL(String(value)).host; } catch { return String(value).slice(0, 80); } }

//By leewheel 2026年11月30日 分段并发下载（老大要求，先核实过 GitHub 支持才动手）：
//  实测 GitHub Release 资产 302 跳到 release-assets.githubusercontent.com（底层 Azure Blob，
//  x-ms-blob-type: BlockBlob），回 `Accept-Ranges: bytes`，Range 请求返回 206 + Content-Range，
//  尾部偏移（bytes=381959380-382483667）同样 206；4/8/16 并发全部完整返回，连续 40 次请求
//  零 429/零 403。本机实测单连接 1.59 MB/s → 4 连接 4.53 MB/s（2.85x）→ 16 连接 5.68 MB/s（3.57x）；
//  8 连接反而掉到 3.30 MB/s（网卡/路由先饱和），所以默认只开 4 段。
//设计取舍：
//  · 每个分段都发**原始 release URL**，让 fetch 自己跟 302 —— 每段都拿到新签名，
//    不会像"先解析最终地址再分给各段"那样，下载超过 1 小时签名过期就 403。
//  · 目标文件先 truncate 到完整大小，各段按偏移 pwrite，绝不各写临时文件再拼（382 MB 的包
//    拼一次要双倍磁盘，玩家盘紧的直接失败）。
//  · 进度按"每段已确认写入字节"求和，重试时把该段清零重算，否则进度会虚高到超 100%。
//  · 分段用**位置写**（pwrite），同一 FileHandle 多段并发写不同偏移是安全的。
const SEGMENT_MIN_SIZE = 64 * 1024 * 1024;   // 小于 64MB 不开分段：握手开销不值
const SEGMENT_COUNT = 4;                      // 实测 4 段最稳，8 段反而慢
const SEGMENT_RETRY = 3;                      // 单段最多重试 3 次（只重试该段，不从头下）

// 探测：一次 1 字节的 Range 请求，同时拿到「总大小」和「支不支持分段」
async function probeRangeSupport(url, { fetchImpl, timeout = 30000, signal }) {
  try {
    const response = await fetchImpl(url, {
      redirect: 'follow',
      headers: { 'User-Agent': 'CoA-Launcher', Range: 'bytes=0-0' },
      signal: AbortSignal.timeout(Math.min(timeout, 8000)),
    });
    if (response.status !== 206) {
      // 200 说明这个源不认 Range（部分镜像会这样），照样能单连接下，只是不能分段
      try { await response.body?.cancel?.(); } catch { /* 已经关掉 */ }
      const total = Number(response.headers.get('content-length')) || 0;
      return { ok: false, total };
    }
    const range = response.headers.get('content-range') || '';
    const match = /\/(\d+)\s*$/.exec(range);
    const total = match ? Number(match[1]) : Number(response.headers.get('content-length')) || 0;
    try { await response.body?.cancel?.(); } catch { /* 1 字节，直接丢 */ }
    return { ok: Boolean(total), total };
  } catch {
    // 探测失败不能当"下载失败"—— 可能是这个源对 Range 请求敏感，退回单连接再试一次
    return { ok: false, total: 0 };
  }
}

async function downloadSegmented(url, target, { fetchImpl, onProgress, signal, timeout, segments, total }) {
  const chunk = Math.ceil(total / segments);
  const progress = new Array(segments).fill(0);
  const file = await fsp.open(target, 'w');
  const controllers = new Set();
  let lastReport = 0;
  let failure = null;

  const sum = () => progress.reduce((a, b) => a + b, 0);
  const report = force => {
    const now = Date.now();
    if (!force && now - lastReport < 100) return;
    lastReport = now;
    onProgress(Math.min(sum(), total), total);
  };
  const abortAll = () => { for (const controller of controllers) { try { controller.abort(); } catch { /* 已取消 */ } } };
  if (signal) {
    if (signal.aborted) abortAll();
    else signal.addEventListener('abort', abortAll, { once: true });
  }

  const runSegment = async (index, start, end) => {
    const want = end - start + 1;
    let attempt = 0;
    for (;;) {
      const controller = new AbortController();
      controllers.add(controller);
      let lastActivity = Date.now();
      let received = 0;
      // 每段自己的看门狗：接上但从没给过数据用 timeout，给过数据后 60 秒没新字节才放弃
      const watchdog = setInterval(() => {
        if (Date.now() - lastActivity > (received ? 60000 : timeout)) {
          try { controller.abort(); } catch { /* 已经取消 */ }
        }
      }, 2000);
      try {
        const response = await fetchImpl(url, {
          redirect: 'follow',
          headers: { 'User-Agent': 'CoA-Launcher', Range: `bytes=${start}-${end}` },
          signal: controller.signal,
        });
        if (response.status !== 206) throw new Error(`HTTP ${response.status}（不支持分段）`);
        let position = start;
        if (response.body && typeof response.body.getReader === 'function') {
          const reader = response.body.getReader();
          for (;;) {
            const { done, value } = await reader.read();
            if (done) break;
            const buffer = Buffer.from(value);
            await file.write(buffer, 0, buffer.length, position);
            position += buffer.length;
            received += buffer.length;
            progress[index] = received;
            lastActivity = Date.now();
            report(false);
          }
        } else {
          const buffer = Buffer.from(await response.arrayBuffer());
          await file.write(buffer, 0, buffer.length, position);
          received += buffer.length;
          progress[index] = received;
          report(false);
        }
        if (received !== want) throw new Error(`分段不完整：${received}/${want} 字节`);
        return;
      } catch (error) {
        progress[index] = 0;   // 该段清零重算，进度不能虚高
        if (signal?.aborted) throw error;
        if (attempt >= SEGMENT_RETRY) throw new Error(`第 ${index + 1} 段（${start}-${end}）重试 ${SEGMENT_RETRY} 次仍失败：${error.message}`);
        attempt += 1;
        await new Promise(resolve => setTimeout(resolve, 300 * attempt));
      } finally {
        clearInterval(watchdog);
        controllers.delete(controller);
      }
    }
  };

  try {
    // 预分配：各段按偏移写之前先把文件撑到完整大小，避免末尾段写的时候文件系统反复扩展
    await file.truncate(total);
    const jobs = [];
    for (let index = 0; index < segments; index += 1) {
      const start = index * chunk;
      if (start >= total) break;
      jobs.push(runSegment(index, start, Math.min(start + chunk, total) - 1));
    }
    const settled = await Promise.allSettled(jobs);
    const rejected = settled.find(item => item.status === 'rejected');
    if (rejected) failure = rejected.reason;
  } catch (error) {
    failure = error;
  } finally {
    signal?.removeEventListener?.('abort', abortAll);
    try { await file.close(); } catch { /* 关不掉也不能盖住真正的失败原因 */ }
  }
  if (failure) throw failure;
  report(true);
  const size = (await fsp.stat(target)).size;
  if (size !== total) throw new Error(`分段写入后大小不对：${size}/${total}`);
  return { file: target, size, url, segments };
}

//By leewheel 2026年11月9日 onProgress 给默认空函数：以前不传就直接 TypeError（下载器被单独调用时）
async function downloadOnce(url, target, { fetchImpl, onProgress = () => {}, signal, timeout = 30000, segments = SEGMENT_COUNT, expectedSize = 0 }) {
  //By leewheel 2026年11月30日 先问一句"这个源认不认 Range、包有多大"：
  // 够大且支持 → 走分段并发；否则原样单连接。
  // 只在**已经知道包够大**（expectedSize，来自 release API 的 asset.size）时才探测 —
  // 小包和错误页场景多一次请求纯属浪费，而且会打乱"第 N 次 fetch 该返回什么"的既有行为。
  if (segments > 1 && Number(expectedSize) >= SEGMENT_MIN_SIZE) {
    const probe = await probeRangeSupport(url, { fetchImpl, timeout, signal });
    // 源报的大小和 API 说的对不上（多半是镜像给了别的文件/错误页）→ 直接判这个源不可用
    if (probe.ok && Math.abs(probe.total - Number(expectedSize)) > 1024) {
      throw new Error(`这个源给的文件大小不对（${probe.total} ≠ ${expectedSize}），换下一个源`);
    }
    if (probe.ok && probe.total >= SEGMENT_MIN_SIZE) {
      try {
        const result = await downloadSegmented(url, target, { fetchImpl, onProgress, signal, timeout, segments, total: probe.total });
        if (/\.zip$/i.test(target) && !(await looksLikeZip(target))) throw new Error('下载到的不是 zip 文件（多半是镜像返回的错误页）');
        return result;
      } catch (error) {
        // 分段这条路自己失败（比如某段老是被掐）→ 清掉半成品，退回单连接再试一次，不让玩家直接失败
        if (signal?.aborted) throw error;
        await fsp.rm(target, { force: true }).catch(() => {});
        onProgress(0, probe.total);
      }
    }
  }
  //By leewheel 2026年11月9日 卡住的镜像必须能自己放弃。
  // 以前只要有外层 signal（更新流程一直会传），`signal || AbortSignal.timeout(30s)` 就永远走外层：
  // 外层没有超时 → 某个镜像接上 TCP 之后一个字节都不发，下载会**无限期**卡在 0%，
  // 玩家只能自己点取消，自动更新看起来就是“死了”。现在加一个“没动静”看门狗：
  //   · 还没开始收数据：timeout（默认 30 秒）内没响应就放弃这个源；
  //   · 已经开始收数据：60 秒没有任何新字节就放弃（正常镜像不会这样，会一直有数据）。
  let lastActivity = Date.now();
  let gotBytes = false;
  const controller = new AbortController();
  const cancel = () => { try { controller.abort(); } catch { /* 已经取消过 */ } };
  if (signal) {
    if (signal.aborted) cancel();
    else signal.addEventListener('abort', cancel, { once: true });
  }
  const watchdog = setInterval(() => {
    const limit = gotBytes ? 60000 : timeout;
    if (Date.now() - lastActivity > limit) cancel();
  }, 2000);
  let response;
  try {
    response = await fetchImpl(url, { redirect: 'follow', headers: { 'User-Agent': 'CoA-Launcher' }, signal: controller.signal });
  } catch (error) {
    clearInterval(watchdog);
    signal?.removeEventListener?.('abort', cancel);
    throw error;
  }
  if (!response.ok) {
    clearInterval(watchdog);
    signal?.removeEventListener?.('abort', cancel);
    throw new Error(`HTTP ${response.status}`);
  }
  const total = Number(response.headers.get('content-length')) || 0;
  const file = fs.createWriteStream(target);
  let done = 0;
  //By leewheel 2026年11月9日 写盘失败（磁盘满、目录只读、被杀毒软件占着）以前**没有挂 error 监听**：
  // EventEmitter 的 'error' 没人接就是主进程未捕获异常 —— 下载到一半直接把启动器打崩。
  // 现在收成一次普通的下载失败，交给外层换源重试。
  let streamError = null;
  file.on('error', error => { streamError = error; });
  // 背压：缓冲区满了就等排空再读下一块，别把整个包堆在内存里
  const write = async chunk => {
    if (streamError) throw streamError;
    if (!file.write(chunk)) await once(file, 'drain');
  };
  //By leewheel 2026年11月8日 进度回调节流到 100ms：每个 chunk 都往界面推一次会让渲染进程
  // 每秒重建几十次进度条（老大反馈“下载过程中 UI 一直在闪烁”）。最后一块照常报，保证 100% 到位。
  let lastReport = 0;
  const report = (now, totalBytes) => {
    const stamp = Date.now();
    if (stamp - lastReport >= 100 || (totalBytes && now === totalBytes)) { lastReport = stamp; onProgress(now, totalBytes); }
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
        report(done, total);
      }
    } else {
      const buffer = Buffer.from(await response.arrayBuffer());
      done = buffer.length;
      await write(buffer);
      onProgress(done, total || done);
    }
  } finally {
    clearInterval(watchdog);
    signal?.removeEventListener?.('abort', cancel);
    // 成功失败都要关句柄；关不掉也不能盖住真正的失败原因（记在 streamError 里）
    try { await new Promise(resolve => file.end(() => resolve())); } catch { /* 见下面的 streamError */ }
  }
  if (streamError) throw new Error(`写入文件失败：${streamError.message}`);
  if (total && done !== total) throw new Error(`下载不完整：${done}/${total} 字节`);
  //By leewheel 2026年11月9日 落地后再验一次“到底是不是 zip”：镜像挂掉时常回 200 + HTML 错误页，
  // 以前只看状态码会把它当成功，一直到解压才报 “tar exit 2”，而且**再也不会换源**。
  // 现在这里判失败 → 外层直接试下一个镜像，玩家不用自己看懂 tar 的报错。
  if (/\.zip$/i.test(target) && !(await looksLikeZip(target))) throw new Error('下载到的不是 zip 文件（多半是镜像返回的错误页）');
  return { file: target, size: done, url };
}

//By leewheel 2026年11月4日 按“镜像优先、GitHub 最后”的顺序逐个试；某个源超时/404/断流就换下一个。
// 全部失败才报错，并把每个源的原因写进错误里，方便判断是镜像挂了还是网络不通。
//By leewheel 2026年11月6日 镜像测速：对每个候选源发一个 256KB 的 Range 请求，量“首字节时间 + 吞吐”。
// 结果按吞吐从高到低排序（吞吐相同看延迟），失败的源排到最后但仍然保留——下载时还会再试一次。
async function probeMirror(url, { fetchImpl = fetch, bytes = 262144, timeout = 8000 } = {}) {
  const started = Date.now();
  try {
    const response = await fetchImpl(url, {
      redirect: 'follow',
      headers: { 'User-Agent': 'CoA-Launcher', Range: `bytes=0-${bytes - 1}` },
      signal: AbortSignal.timeout(timeout),
    });
    if (!response.ok && response.status !== 206) throw new Error(`HTTP ${response.status}`);
    const firstByte = Date.now() - started;
    let received = 0;
    let head = Buffer.alloc(0);
    if (response.body && typeof response.body.getReader === 'function') {
      const reader = response.body.getReader();
      for (;;) {
        const { done, value } = await reader.read();
        if (done) break;
        const chunk = Buffer.from(value || []);
        if (head.length < 4) head = Buffer.concat([head, chunk.subarray(0, 4 - head.length)]);
        received += chunk.length;
        if (received >= bytes) break;
      }
      await reader.cancel().catch(() => {});
    } else {
      const buffer = Buffer.from(await response.arrayBuffer());
      received = buffer.length;
      head = buffer.subarray(0, 4);
    }
    //By leewheel 2026年11月6日 只有“真的是 zip”才算这个源可用：镜像挂了常返回 200 + HTML 错误页，
    // 光看状态码会把错误页当成下载成功（实弹：资产还不存在时 ghfast 也回 200）。
    const looksZip = head.length >= 2 && head[0] === 0x50 && head[1] === 0x4B;
    if (!looksZip && /\.zip($|\?)/i.test(url)) throw new Error('返回的不是 zip（多半是镜像错误页）');
    const spent = Math.max(1, Date.now() - started);
    return { url, ok: true, ms: spent, firstByteMs: firstByte, bytes: received, kbps: Math.round((received / 1024) * 1000 / spent) };
  } catch (error) {
    return { url, ok: false, ms: Date.now() - started, firstByteMs: 0, bytes: 0, kbps: 0, error: String(error?.message || error).split(/\r?\n/)[0] };
  }
}

/** 给一个 release 资产地址测所有候选源（并行，谁先回谁先记），按速度排序返回（失败的排最后） */
async function rankMirrors(url, { fetchImpl = fetch, mirrors = DEFAULT_MIRRORS, onLine = () => {} } = {}) {
  const candidates = mirrorCandidates(url, mirrors);
  const hostOf = candidate => { try { return new URL(candidate).host; } catch { return candidate; } };
  const probes = candidates.map(candidate => probeMirror(candidate, { fetchImpl }).then(result => {
    onLine(result.ok ? `测速：${hostOf(candidate)} ${result.kbps} KB/s（首字节 ${result.firstByteMs}ms）` : `测速：${hostOf(candidate)} 不可用（${result.error}）`);
    return result;
  }));
  const results = await Promise.all(probes);
  results.sort((a, b) => (b.ok ? 1 : 0) - (a.ok ? 1 : 0) || b.kbps - a.kbps || a.firstByteMs - b.firstByteMs);
  return results;
}

/** 下载失败重试顺序：用测速结果里 ok 的源（保持速度排序），最后补 GitHub 直连 */
function mirrorsFromRanking(ranking, fallback = DEFAULT_MIRRORS) {
  const good = (ranking || []).filter(item => item.ok && item.url);
  if (!good.length) return fallback;
  // 排行里存的是“完整镜像地址”，这里还原成镜像前缀/模板，交给 mirrorCandidates 重新拼
  return good.map(item => {
    if (item.url.includes('mirrors.tuna.tsinghua.edu.cn')) return 'https://mirrors.tuna.tsinghua.edu.cn/github-release/{owner}/{repo}/{tag}/{asset}';
    if (item.url.includes('mirrors.aliyun.com')) return 'https://mirrors.aliyun.com/github-release/{owner}/{repo}/{tag}/{asset}';
    const match = /^(https?:\/\/[^/]+\/)/.exec(item.url);
    return match ? match[1] : '';
  }).filter(Boolean);
}

async function download(url, target, { fetchImpl, onProgress = () => {}, signal, mirrors = DEFAULT_MIRRORS, timeout = 30000, expectedSize = 0 } = {}) {  await fsp.mkdir(path.dirname(target), { recursive: true });
  const candidates = mirrorCandidates(url, mirrors);
  const failures = [];
  for (const candidate of candidates) {
    try {
      //By leewheel 2026年11月30日 expectedSize 透传下去：只有它 ≥64MB 才开分段并发下载
      const result = await downloadOnce(candidate, target, { fetchImpl, onProgress, signal, timeout, expectedSize });
      result.mirror = candidate === url ? '' : candidate.slice(0, candidate.length - url.length);
      return result;
    } catch (error) {
      failures.push(`${hostOfUrl(candidate)}：${String(error.message || error).split(/\r?\n/)[0]}`);
      await fsp.rm(target, { force: true }).catch(() => {});
      if (signal?.aborted) break;
    }
  }
  //By leewheel 2026年11月9日 玩家自己点“取消”和“所有源都挂了”要分得清：
  // 以前取消也报“下载失败，所有源都不可用（…aborted…）”，看着像网络故障。
  if (signal?.aborted) {
    const cancelled = new Error('下载已取消（还没有改动任何文件）');
    cancelled.code = 'CANCELLED';
    throw cancelled;
  }
  throw new Error(`下载失败，所有源都不可用（${failures.join('；')}）`);
}

async function extractZip(zip, destination, onLine) {
  await fsp.mkdir(destination, { recursive: true });
  await new Promise((resolve, reject) => {
    const child = spawn(TAR, ['-xf', zip, '-C', destination], { windowsHide: true });
    let tail = '';
    const read = chunk => { tail = String(chunk).trim().split(/\r?\n/).pop() || tail; onLine?.(String(chunk).trim()); };
    child.stdout.on('data', read);
    child.stderr.on('data', read);
    child.once('error', reject);
    child.once('exit', code => (code === 0 ? resolve() : reject(new Error(`解压失败（tar exit ${code}）：${tail}`))));
  });
}

// 更新包顶层若只有一层目录（如 CoA-Update-1.2.0/），把它剥掉
async function contentRoot(folder) {
  const entries = await fsp.readdir(folder, { withFileTypes: true }).catch(() => []);
  const dirs = entries.filter(entry => entry.isDirectory());
  const files = entries.filter(entry => entry.isFile());
  if (dirs.length === 1 && !files.length) return path.join(folder, dirs[0].name);
  return folder;
}

// ---------------------------------------------------------------- 目录/文件小工具
//By leewheel 2026年11月4日 更新包里的目录名大小写不固定（Server/server、SQL/sql、Configs/configs），按名字不区分大小写找。
async function findDir(parent, names) {
  const entries = await fsp.readdir(parent, { withFileTypes: true }).catch(() => []);
  const wanted = names.map(name => name.toLowerCase());
  const hit = entries.find(entry => entry.isDirectory() && wanted.includes(entry.name.toLowerCase()));
  return hit ? path.join(parent, hit.name) : '';
}

//By leewheel 2026年11月4日 递归列出文件：{ file: 绝对路径, rel: 相对路径 }
async function walkFiles(dir, base = dir, out = []) {
  const entries = await fsp.readdir(dir, { withFileTypes: true }).catch(() => []);
  for (const entry of entries) {
    const full = path.join(dir, entry.name);
    if (entry.isDirectory()) { await walkFiles(full, base, out); continue; }
    out.push({ file: full, rel: path.relative(base, full) });
  }
  return out;
}

// ---------------------------------------------------------------- 分发
//By leewheel 2026年11月30日 插件「先删后拷」
// 只对「包内带了、客户端也存在」的插件目录动手；玩家自己装的第三方插件（包里没有同名目录）一律不碰。
// 删之前把旧目录挪到 <客户端>\.coa-removed-addons\<时间戳>\<插件名>\（不真删，出问题能捞回来），
// 更新成功后再清掉这一批（下次更新还会重新生成，不会无限堆积）。
async function replaceAddonDirs(clientFrom, clientRoot, onLine) {
  const srcRoot = path.join(clientFrom, 'Interface', 'AddOns');
  const dstRoot = path.join(clientRoot, 'Interface', 'AddOns');
  if (!fs.existsSync(dstRoot)) return 0;

  const stamp = new Date().toISOString().replace(/[:.]/g, '-');
  const bin = path.join(clientRoot, '.coa-removed-addons', stamp);

  // ① 清单式删除：包内 .coa-remove.txt 一行一个插件名（官方已改名、旧目录必须整个消失的那些）
  //    —— 以前的「[已停用]」空壳 toc 会让客户端报「无法读取 X：禁用」，N 键天赋都打不开，改成直接删。
  const targets = new Set();
  const listFile = path.join(srcRoot, '.coa-remove.txt');
  if (fs.existsSync(listFile)) {
    const text = await fsp.readFile(listFile, 'utf8').catch(() => '');
    for (const line of text.split(/\r?\n/)) {
      const name = line.trim();
      if (name && !name.startsWith('#')) targets.add(name);
    }
  }

  // ② 同名替换：包内带了这个插件目录，客户端也有 → 先删旧再拷新
  if (fs.existsSync(srcRoot)) {
    for (const entry of await fsp.readdir(srcRoot, { withFileTypes: true })) {
      if (!entry.isDirectory()) continue;
      if (targets.has(entry.name)) continue;
      if (fs.existsSync(path.join(dstRoot, entry.name))) targets.add(entry.name);
    }
  }

  if (!targets.size) return 0;

  const removedNames = [];
  for (const name of targets) {
    const from = path.join(dstRoot, name);
    if (!fs.existsSync(from)) continue;
    try {
      await fsp.mkdir(bin, { recursive: true });
      await fsp.rename(from, path.join(bin, name));
      removedNames.push(name);
    } catch (error) {
      // 跨盘或占用时 rename 会失败，退化成直接删；包里有同名目录时下一步会立刻补回来
      try {
        await fsp.rm(from, { recursive: true, force: true });
        removedNames.push(name);
      } catch (error2) {
        throw new Error(`旧插件目录既挪不走也删不掉：Interface\\AddOns\\${name}（${error2.message}）。更新中止，请完全退出游戏后重试`);
      }
    }
  }
  if (removedNames.length) {
    onLine(`客户端插件：已清掉 ${removedNames.length} 个旧目录（备份在 .coa-removed-addons\\${stamp}），准备复制新版`);
  }
  try {
    globalThis.__coaAddonBin = removedNames.length ? bin : '';
  } catch {}
  return removedNames.length;
}

// 更新成功后清掉本次的插件备份（失败则保留，方便手动恢复）
async function dropAddonBin(clientRoot, onLine) {
  const bin = globalThis.__coaAddonBin;
  if (!bin) return;
  try {
    await fsp.rm(bin, { recursive: true, force: true });
    const parent = path.dirname(bin);
    const left = await fsp.readdir(parent).catch(() => []);
    if (!left.length) await fsp.rmdir(parent).catch(() => {});
    onLine('客户端插件：旧目录备份已清理');
  } catch (error) {
    onLine(`提示：旧插件备份没清掉（${path.basename(bin)}），可手动删除 Client\\.coa-removed-addons`);
  }
  try { delete globalThis.__coaAddonBin; } catch {}
}

async function copyTree(from, to, { onFile = () => {}, beforeOverwrite = null, skip = null, only = null } = {}) {
  let count = 0;
  let skipped = 0;
  async function walk(source, target) {
    const entries = await fsp.readdir(source, { withFileTypes: true });
    for (const entry of entries) {
      const src = path.join(source, entry.name);
      const dst = path.join(target, entry.name);
      //By leewheel 2026年11月4日 有些子树不归位（server\SQL 是要导入数据库的，不能原样拷进 Server\）
      if (skip && skip(path.relative(from, src).split(path.sep).join('/'))) continue;
      if (entry.isDirectory()) { await walk(src, dst); continue; }
      //By leewheel 20261204 【修 bug】only 过滤之前是**声明缺失**的：1949 行整档 MPQ 分发传了
      //  only: /\.mpq$/i 想只拷 *.mpq 整档，但 copyTree 签名没有这个参数，条件被静默丢弃，
      //  mpq\ 目录下所有文件（含非 .mpq 的附属文件）都会被拷进 Client\Data。这里补上实现。
      if (only && !only.test(entry.name)) continue;
      await fsp.mkdir(path.dirname(dst), { recursive: true });
      //By leewheel 20261204 内容完全一致就跳过拷贝，只省磁盘 IO，不动包内任何东西：
      //  累积包每版都会带上全部历史内容（coa-data 364MB、SQL 28MB 这些玩家早就有），
      //  原来无条件 copyFile 会把 800MB+ 全部重写一遍。这里先比大小、再比 md5，
      //  完全相同就不写盘。文件被玩家改坏时 md5 不同，照样覆盖修复，修复能力不减。
      //  注意：跳过时不写快照 —— 快照是为了“能回退到更新前”，没被覆盖的文件本来就不用回退。
      {
        const srcStat = await fsp.stat(src).catch(() => null);
        const dstStat = await fsp.stat(dst).catch(() => null);
        if (srcStat && dstStat && srcStat.size === dstStat.size) {
          let equal = false;
          try { equal = (await fileMd5(src)) === (await fileMd5(dst)); } catch { equal = false; }
          if (equal) { skipped++; count++; onFile(dst, src, true); continue; }
        }
      }
      //End By leewheel
      //By leewheel 2026年11月9日 覆盖前留一份（单一目录，见 snapshotWriter）
      if (beforeOverwrite) await beforeOverwrite(dst);
      //By leewheel 2026年11月9日 文件被占用（世界服还没退干净、杀毒软件锁着）时必须说清是哪个文件：
      // 以前直接把 EBUSY 甩给界面，玩家只看到一句英文 errno，根本不知道该怎么办。
      try {
        await fsp.copyFile(src, dst);
      } catch (error) {
        if (error && ['EBUSY', 'EPERM', 'EACCES', 'ETXTBSY'].includes(error.code)) {
          throw new Error(`文件被占用，无法覆盖：${path.relative(from, src).split(path.sep).join('/')}（服务器可能还没完全退出，或者被其它程序锁着）。更新中止`);
        }
        throw error;
      }
      count++;
      onFile(dst, src, false);
    }
  }
  await fsp.mkdir(to, { recursive: true });
  await walk(from, to);
  //By leewheel 20261204 保持返回数字（调用方都按“文件数”用），跳过数用 lastSkipped 取。
  copyTree.lastSkipped = skipped;
  return count;
}

// 客户端 Data 下所有 mpq（用于给 dbc 找归属）
async function clientMpqs(clientRoot) {
  const data = path.join(clientRoot, 'Data');
  const names = await fsp.readdir(data).catch(() => []);
  return names.filter(name => /\.mpq$/i.test(name)).map(name => path.join(data, name));
}

//By leewheel 2026年11月7日 收集 client\data\mpq\ 下的条目补丁，按“目标档”分组。
// 支持多级档路径：data\mpq\patch-ZZN.mpq\X.dbc 与 data\mpq\enUS\locale-enUS.MPQ\Interface\X.lua 都认。
// 旧实现只认一级目录，enUS 这种两级路径会把目录当成档名，注入必然失败后被静默跳过（文件就丢了）。
async function collectMpqPatchGroups(root) {
  const groups = new Map();
  async function walk(dir) {
    const entries = await fsp.readdir(dir, { withFileTypes: true }).catch(() => []);
    for (const entry of entries) {
      if (!entry.isDirectory()) continue;
      //By leewheel 2026年12月2日 跳过「已禁用」目录（zhCN.disabled 这类）：
      // 这类目录是「暂时关掉但还没删」的标记，里面的档在玩家客户端上并不叫这个名字。
      // 把它当注入目标会拼出 Data\zhCN.disabled\patch-zhCN-3.MPQ，客户端没有这个文件，
      // 整次更新就中止在 DBC 阶段（2026-12-02 实弹：全服更新失败）。
      if (/\.disabled$/i.test(entry.name)) continue;
      const full = path.join(dir, entry.name);
      if (/\.mpq$/i.test(entry.name)) {
        const archiveRel = path.relative(root, full).split(path.sep).join('/');
        if (!groups.has(archiveRel)) groups.set(archiveRel, { archiveRel, files: [] });
        for (const item of await walkFiles(full)) {
          groups.get(archiveRel).files.push({ file: item.file, arcName: item.rel.split(path.sep).join('\\') });
        }
        //By leewheel 2026年12月9日 原来这里读 <档名>.listfile.txt 当“完整清单”，用来一次写出全量 listfile。
        // 老大定案不再写 (listfile) 之后这条通道没有消费者了，直接停用：
        // 清单唯一的作用就是写 listfile，留着只会让人以为包里少了份清单。
      } else {
        await walk(full);
      }
    }
  }
  await walk(root);
  return [...groups.values()];
}

// dbc → mpq 映射：更新包里的 dbc-map.json，形如 { "Spell.dbc": "patch-ZZN.mpq", "*.dbc": "patch-M.MPQ" }
async function readDbcMap(world) {
  for (const relative of ['dbc-map.json', 'dbc/dbc-map.json', 'update.json']) {
    try {
      const data = JSON.parse(await fsp.readFile(path.join(world, relative), 'utf8'));
      const map = data.dbcMap || data.dbc || data.map;
      if (map && typeof map === 'object') return map;
    } catch {}
  }
  return null;
}

//By leewheel 20261212 单条目注入必须顺手把名字登记进 (listfile)。
// injectFile 只负责写内容，不碰清单；新表（allowCreate）落地后就成了"有块没名字"：
// Ladik 里显示成 File0000001.xxx 摆在根目录，下一次注入还会被清单安全门整份拒写。
// patch-B.MPQ 里那 7 个 Interface 文件就是这么留下的（2026-12-12 实测，7 个名字全靠哈希反查才定死）。
// 这里只做"补登记"，成功与否都不影响本次注入的结论，失败只记一行提示。
function registerArchivedName(archive, arcName, notify) {
  try {
    const reg = mpq.appendToListfile(archive, [arcName]);
    if (reg && reg.ok === false && notify) notify(`⚠ ${path.basename(archive)} 的 (listfile) 没能补登记 ${arcName}：${reg.message || reg.reason || '原因不明'}`);
    return reg;
  } catch (error) {
    if (notify) notify(`⚠ ${path.basename(archive)} 的 (listfile) 补登记失败：${error.message}`);
    return null;
  }
}

// 把 dbc 注入客户端补丁档：先按映射，找不到就扫描所有档里含该表的那个
//By leewheel 2026年11月26日 规则变更（老大定案）：改过的 DBC 一律进 patch-ZZN.mpq。
// ZZN 是最后加载的补丁档，放这里必然盖掉 patch-M / patch-S / patch-ZG 里的旧版本，
// 不会出现“两个版本哪个生效”的问题。只有包里显式写了语言档（enUS\speech-enUS.MPQ 等，
// 加载比 ZZN 更晚）才按包指定的档走。
// 另外：档里原本没有这张表时必须能新建条目（allowCreate），否则“这次新加的表”
// 在客户端永远注不进去 —— 以前只替换已有条目，新表直接被跳过。
async function injectDbc(clientRoot, dbcFile, { map = null, onLine = () => {} } = {}) {
  const table = path.basename(dbcFile);
  const arcName = `DBFilesClient\\${table}`;
  const wantArchive = map && (map[table] || map['*'] || map[table.toLowerCase()]);
  const archives = await clientMpqs(clientRoot);
  const zzn = archives.find(file => /^patch-ZZN\.mpq$/i.test(path.basename(file)));
  const preferred = wantArchive
    ? archives.filter(file => path.basename(file).toLowerCase() === String(wantArchive).toLowerCase())
    : (zzn ? [zzn] : []);
  const ordered = preferred.concat(archives.filter(file => !preferred.includes(file)));
  const payload = await fsp.readFile(dbcFile);
  for (const archive of ordered) {
    let check;
    try {
      check = mpq.injectFile(archive, arcName, payload, { dryRun: true, allowCreate: true });
    } catch { continue; }
    if (!check.ok) continue;
    //By leewheel 20261121 注入必须压缩：MPQ 只追加不回收，Spell.dbc 这种表未压缩一次就吃掉 248 MB，
    // 累积几次会把补丁档顶到 4 GB（MPQ 的偏移字段是 32 位）→ 客户端整档读不了。
    // 实测 248 MB 压到 17.6 MB，注入约 14 秒，读回记录数与中文都正常。
    const result = mpq.injectFile(archive, arcName, payload, { compress: true, allowCreate: true });
    //End By leewheel
    //By leewheel 20261212 注入成功就把名字补登记进 (listfile)，别留下"有块没名字"
    if (result && result.ok) registerArchivedName(archive, arcName, onLine);
    onLine(`已注入 ${table} → ${path.basename(archive)}（${(payload.length / 1024).toFixed(0)} KB）`);
    return { table, archive: path.basename(archive), size: payload.length, ok: result.ok };
  }
  return { table, archive: '', size: payload.length, ok: false, reason: '归档里没有这张表' };
}

//By leewheel 2026年11月26日 按【更新包给的档】注入：client\data\dbc\patch-ZZN.mpq\X.dbc → Client\Data\patch-ZZN.mpq
// 档里原本没有这张表时按 MPQ 规则新建条目（allowCreate），否则新增的表永远落不了地。
// 只有指定档不存在时，才退回“找含该表的档”的老办法。
async function injectIntoArchive(clientRoot, archive, dbcFile, { map = null, onLine = () => {}, warnings = [] } = {}) {
  const table = path.basename(dbcFile);
  const arcName = `DBFilesClient\\${table}`;
  const payload = await fsp.readFile(dbcFile);
  if (archive && fs.existsSync(archive)) {
    let check = null;
    try { check = mpq.injectFile(archive, arcName, payload, { dryRun: true, allowCreate: true }); } catch (error) { warnings.push(`${path.basename(archive)} 读取失败：${error.message}`); }
    if (check?.ok) {
      //By leewheel 20261121 同上：按更新包指定档注入时也要压缩，否则补丁档会被未压缩的大表顶爆 4 GB。
      const result = mpq.injectFile(archive, arcName, payload, { compress: true, allowCreate: true });
      //End By leewheel
      //By leewheel 20261212 同上：按更新包指定档注入后也要把名字补登记进 (listfile)
      if (result && result.ok) registerArchivedName(archive, arcName, line => warnings.push(line));
      onLine(`已注入 ${table} → ${path.basename(archive)}（按更新包指定）`);
      return { table, archive: path.basename(archive), size: payload.length, ok: result.ok };
    }
    warnings.push(`${path.basename(archive)} 里没有 ${table}，改按“含该表的档”注入`);
  } else if (archive) {
    warnings.push(`更新包指定的补丁档不存在：${path.relative(clientRoot, archive)}`);
  }
  return injectDbc(clientRoot, dbcFile, { map, onLine });
}

//By leewheel 2026年11月26日 【DBC 双发布规则】（老大 2026-11-26 定案。改这个函数前先读完这段）
//
// 规则约定目录：更新包里的 client\data\dbc\**\*.dbc，四种写法都算：
//   client\data\dbc\patch-ZZN.mpq\Spell.dbc        （按档名子目录）
//   client\data\dbc\enUS\speech-enUS.MPQ\X.dbc     （带语言子目录）
//   client\data\dbc\*.dbc                          （平铺，老格式，自动找档）
//   Client\Data\dbc\... / <包>\dbc\ / <包>\chsspell\（老包的等价目录）
//
// 落位规则 —— 这张表必须【同时】发到两边，任何一侧没到位都算更新失败，不许降级成警告：
//   ① 客户端：注入 Client\Data\<对应补丁档>\DBFilesClient\<表名>.dbc（zip 压缩注入，防 4 GB 上限）
//   ② 服务端：拷进 <Server>\<DataDir>\dbc\<子目录镜像>\<表名>.dbc，拷完回读字节数必须与源一致
//
// 为什么必须双发：服务端 DBC 是技能/物品/地图校验的权威来源，只发客户端会出现
//   “客户端能看、服务端不认”，或服务端旧表把客户端新表又盖回去。
// 实弹：2026-11-21 那轮 20 张表只放进了更新包、没真正落地，服务端与客户端双双停在旧表，
//   客户端 Spell.dbc 少 3943 条技能 → 玩家端技能书空图标、描述全错，被当成“汉化没做完”。
// 核对阶段 checkUpdate 按同一规则，用“客户端负载”去比服务端副本，两边必须字节一致。
async function applyDbcTree({ clientRoot, serverRoot, dbcRoot, map = null, onLine = () => {}, warnings = [] } = {}) {
  const layout = serverLayout(serverRoot);
  const serverDbcDir = path.join(serverRoot, ...String(layout.data || 'ClientData').split('/'));
  const dbcDir = path.join(serverDbcDir, 'dbc');
  const files = (await walkFiles(dbcRoot)).filter(item => /\.dbc$/i.test(item.rel));
  const injected = [];
  for (const item of files) {
    const parts = item.rel.split(path.sep);
    const table = parts[parts.length - 1];
    const mpqAt = parts.findIndex(part => /\.mpq$/i.test(part));
    const sub = mpqAt >= 0 ? parts.slice(0, mpqAt) : [];
    const archiveName = mpqAt >= 0 ? parts[mpqAt] : '';
    const archive = archiveName ? path.join(clientRoot, 'Data', ...sub, archiveName) : '';

    // ② 服务端（双发布的后半边）：拷贝失败即中止。
    //By leewheel 2026年11月26日 服务端副本必须**平铺**到 <DataDir>\dbc\ 下：
    // 服务端只按 `dbc\<表名>.dbc` 直读，不递归子目录。原来按客户端的 MPQ 档名镜像落地
    // （拷成 dbc\patch-ZZN.mpq\Spell.dbc），玩家服务端拿到新表却一张都读不到。
    const serverTarget = path.join(dbcDir, table);
    let copied = null;
    try {
      await fsp.mkdir(path.dirname(serverTarget), { recursive: true });
      await fsp.copyFile(item.file, serverTarget);
      copied = await fsp.stat(serverTarget);
    } catch (error) {
      throw new Error(`DBC ${table} 拷贝到服务端 ${path.relative(serverRoot, serverTarget)} 失败：${error.message}。更新中止`);
    }
    const source = await fsp.stat(item.file);
    if (!copied || copied.size !== source.size)
      throw new Error(`DBC ${table} 服务端副本不完整（源 ${source.size} 字节 ≠ 目标 ${copied ? `${copied.size} 字节` : '缺失'}）。更新中止`);

    // ① 客户端：注入补丁档
    const result = await injectIntoArchive(clientRoot, archive, item.file, { map, onLine, warnings });
    //By leewheel 2026年11月7日 注入失败就是文件没到位，必须中止更新，不能只记警告放过。
    if (!result.ok) throw new Error(`DBC ${table} 没能注入任何补丁档（${result.reason || '归档里没有这张表'}）。更新中止`);
    onLine(`↳ 服务端同步 ${table} → ${path.relative(serverRoot, serverTarget)}（${copied.size} 字节）`);
    injected.push({ ...result, file: item.rel, serverPath: serverTarget, serverSize: copied.size });
  }
  return injected;
}

// ---------------------------------------------------------------- SQL
function mysqlPaths(serverRoot) {
  const exe = path.join(serverRoot, 'mysql', 'bin', 'mysql.exe');
  const ini = path.join(serverRoot, 'mysql', 'admin-client.ini');
  //By leewheel 2026年11月11日 admin-client.ini 不再是必需项：数据库地址走 Server\my.ini（端口）
  // 与 configs\worldserver.conf（用户、库名），这个 ini 只在没有连接串时借一下账号。
  if (!fs.existsSync(exe)) throw new Error('服务器目录里没有 mysql\\bin\\mysql.exe，整合包不完整');
  return { exe, ini: fs.existsSync(ini) ? ini : '' };
}

//By leewheel 2026年11月9日 有连接串就不需要 admin-client.ini。
// 原来 mysqlQuery/importSqlFile 无条件调 mysqlPaths，只要整合包里没有 ini 就直接抛
// 「读不到表结构：缺少 mysql/admin-client.ini」——开发机正是这种情况，worldserver.conf 里
// 那三条连接串本来就够用。现在按“有 conn 走 -h/-P/-u/-p，没 conn 才回落到 ini”。
function mysqlClient(serverRoot, conn = null) {
  const exe = path.join(serverRoot, 'mysql', 'bin', 'mysql.exe');
  if (!fs.existsSync(exe)) throw new Error('服务器目录里没有 mysql\\bin\\mysql.exe，整合包不完整');
  if (conn) return { exe, args: mysqlArgsFor(conn) };
  //By leewheel 2026年11月11日 没有连接串时按 Server\my.ini 的端口 + 借来的账号连，
  // 不再一上来就报“缺少 admin-client.ini”：启动参数本来就在 Server\my.ini。
  const mine = readMysqlIni(serverRoot);
  const client = readAdminClient(serverRoot);
  if (mine && client.user) {
    return { exe, args: mysqlArgsFor({ host: client.host || '127.0.0.1', port: mine.port, user: client.user, pass: client.pass || '', db: '' }) };
  }
  const ini = path.join(serverRoot, 'mysql', 'admin-client.ini');
  if (fs.existsSync(ini)) return { exe, args: [`--defaults-file=${ini}`, '--default-character-set=utf8mb4'] };
  throw new Error('读不到数据库地址：Server\\configs\\worldserver.conf 里没有连接串，Server\\my.ini 也没有端口');
}
//End By leewheel

//By leewheel 2026年11月11日 端口以 Server\my.ini 为准。
// 老大明确：MySQL 就在 Server\mysql\bin，启动参数就在 Server\my.ini。
// 原来的兜底是拿 mysql\admin-client.ini 当数据库地址，报错文案也只提它，
// 让人以为启动器连库靠的是那个客户端配置 —— 实际它只是 worldserver.conf 读不到时借账号用的。
function readMysqlIni(serverRoot) {
  const ini = path.join(serverRoot, 'my.ini');
  let text = '';
  try { text = fs.readFileSync(ini, 'utf8'); } catch { return null; }
  const port = Number((text.match(/^\s*port\s*=\s*(\d+)/m) || [])[1]) || 0;
  if (!port) return null;
  return { port };
}

//By leewheel 2026年11月11日 只借账号，不借地址：admin-client.ini 是给 mysqladmin 用的客户端配置，
// 里面的 host/port 不是数据库权威地址（权威是 my.ini 的 port + worldserver.conf 的连接串）。
function readAdminClient(serverRoot) {
  const ini = path.join(serverRoot, 'mysql', 'admin-client.ini');
  let text = '';
  try { text = fs.readFileSync(ini, 'utf8'); } catch { return {}; }
  const read = key => {
    const match = text.match(new RegExp(`^\\s*${key}\\s*=\\s*(.+?)\\s*$`, 'mi'));
    return match ? match[1] : '';
  };
  return { host: read('host'), port: Number(read('port')) || 0, user: read('user'), pass: read('password') };
}

//By leewheel 2026年11月5日 连库不猜端口：直接读 worldserver.conf 里那三条连接串
// （LoginDatabaseInfo / WorldDatabaseInfo / CharacterDatabaseInfo）。
// 之前用 mysql/admin-client.ini（3396），但世界服实际连的是 3395——启动器自己拉起的 3396 实例起不来时，
// 更新会卡在“等数据库就绪”要玩家手动开库，这是错的。
function readDbConfig(serverRoot) {
  const conf = path.join(serverRoot, 'configs', 'worldserver.conf');
  let text = '';
  try { text = fs.readFileSync(conf, 'utf8'); } catch { return {}; }
  //By leewheel 2026年11月11日 玩家手里的 worldserver.conf 有带引号和不带引号两种写法，
  // 原来只认 `"..."`，不带引号的一律解析失败、直接掉到 admin-client.ini 那条老路上去。
  const parse = (key, fallback) => {
    const match = text.match(new RegExp(`^[ \\t]*${key}[ \\t]*=[ \\t]*"?([^"\\r\\n]+)"?[ \\t]*$`, 'm'));
    if (!match) return null;
    const [host, port, user, pass, db] = match[1].trim().split(';');
    return { host: host || '127.0.0.1', port: Number(port) || 3306, user: user || '', pass: pass || '', db: db || fallback };
  };
  const out = {
    auth: parse('LoginDatabaseInfo', 'acore_auth'),
    world: parse('WorldDatabaseInfo', 'acore_world'),
    characters: parse('CharacterDatabaseInfo', 'acore_characters'),
  };
  const resolved = Object.fromEntries(Object.entries(out).filter(([, value]) => value));
  const mine = readMysqlIni(serverRoot);
  if (Object.keys(resolved).length) {
    //By leewheel 2026年11月11日 端口一律以 Server\my.ini 为准（老大：启动参数就在 Server\my.ini）。
    // worldserver.conf 里的端口和 my.ini 不一致时，只有 my.ini 那个才是启动器真正拉起来的实例，
    // 按 conf 上的旧端口去连只会连到别的库、或者干脆连不上。
    if (mine) for (const key of Object.keys(resolved)) resolved[key] = { ...resolved[key], port: mine.port };
    return resolved;
  }
  if (!mine) return resolved;
  const client = readAdminClient(serverRoot);
  const base = { host: client.host || '127.0.0.1', port: mine.port, user: client.user || 'acore', pass: client.pass || 'acore' };
  const guess = {
    auth: { ...base, db: 'acore_auth' },
    world: { ...base, db: 'acore_world' },
    characters: { ...base, db: 'acore_characters' },
  };
  return guess;
}

// 按连接串拼 mysql.exe 参数（用 -h/-P/-u/-p 直连，不依赖 admin-client.ini）
function mysqlArgsFor(conn) {
  const args = ['-h', conn.host, '-P', String(conn.port), '-u', conn.user, `-p${conn.pass}`, '--connect-timeout=5', '--default-character-set=utf8mb4'];
  //By leewheel 2026年11月9日 必须带默认库。
  // 少了 --database，`SELECT setting_value FROM coa_bot_settings` 会直接报
  // ERROR 1046 (3D000) No database selected —— 界面上这句话又被当成“表还没建”，
  // 于是老大看到的是「数据库里还没有 coa_bot_settings 表」，实际上表存在、只是没选库。
  if (DATABASE.test(String(conn.db || ''))) args.push(`--database=${conn.db}`);
  return args;
}

//By leewheel 2026年11月9日 把 execFile 的「Command failed: <整条命令行>\n<stderr>」收成一行 MySQL 原文。
// 两个作用：① 界面不再刷一整行 mysql.exe 参数；② 错误分类不会再把命令行里出现的表名当成“表不存在”。
function mysqlFailLine(error) {
  const text = String(error?.message || error || '');
  const line = text.split(/\r?\n/).map(part => part.trim())
    .filter(part => part && !/^Command failed:/i.test(part) && !/Using a password on the command line/i.test(part))
    .pop();
  return line || '连接数据库失败（没有任何输出）';
}

async function mysqlQuery(serverRoot, sql, conn = null) {
  const { exe, args } = mysqlClient(serverRoot, conn);
  try {
    const { stdout } = await exec(exe, [...args, '--batch', '--skip-column-names', '-e', sql], { windowsHide: true, timeout: 30000 });
    return String(stdout).trim();
  } catch (error) {
    //By leewheel 2026年11月9日 只抛 MySQL 的原文，别把整条命令行甩给界面
    throw new Error(mysqlFailLine(error));
  }
}

//By leewheel 2026年11月5日 等 MySQL 真正能连：轮询 SELECT 1，默认最多等 120 秒。
// 传 conn 就按世界服实际的连接串探测；没传就退回 admin-client.ini。
async function waitForMysql(serverRoot, { timeoutMs = 120000, onLine = () => {}, conn = null } = {}) {
  const started = Date.now();
  let last = '';
  while (Date.now() - started < timeoutMs) {
    try { await mysqlQuery(serverRoot, 'SELECT 1', conn); return true; }
    catch (error) { last = String(error.message).split(/\r?\n/).filter(Boolean).pop() || String(error.message); }
    await new Promise(resolve => setTimeout(resolve, 1500));
  }
  onLine(`等待数据库超时（${Math.round(timeoutMs / 1000)} 秒）：${last}`);
  return false;
}

// 单个 SQL 文件（可指定数据库；conn 为 worldserver.conf 里的连接串）
async function importSqlFile(serverRoot, file, database = '', conn = null) {
  //By leewheel 2026年11月9日 走 mysqlClient：有连接串就不依赖 admin-client.ini（同 mysqlQuery）
  // mysqlArgsFor 现在自带 --database=<连接串里的库>，导入指定库时要先摘掉它，避免两个 --database 打架。
  const { exe, args: raw } = mysqlClient(serverRoot, conn);
  const args = [...raw.filter(arg => !/^--database=/.test(arg)), '--batch'];
  if (database) args.push(`--database=${database}`);
  await new Promise((resolve, reject) => {
    const child = spawn(exe, args, { windowsHide: true, stdio: ['pipe', 'pipe', 'pipe'] });
    let error = '';
    child.stderr.on('data', chunk => { error += chunk; });
    child.once('error', reject);
    child.once('exit', code => {
      if (code === 0) resolve();
      else reject(new Error(`${path.basename(file)} 导入失败：${String(error).trim().split(/\r?\n/).filter(line => !/Using a password/i.test(line)).pop() || `mysql exit ${code}`}`));
    });
    fs.createReadStream(file).pipe(child.stdin);
  });
}

// 库名 → 用哪条连接串（acore_auth / acore_world / acore_characters，以及它们的 *_reborn 变体）
function connForDatabase(conns, database) {
  if (!conns) return null;
  if (/auth/i.test(database)) return conns.auth || conns.world || null;
  if (/characters/i.test(database)) return conns.characters || conns.world || null;
  return conns.world || conns.auth || conns.characters || null;
}

//By leewheel 2026年12月1日 已导入记录（老大 2026-12-01 要求：全量包不能每次把 994 个脚本全跑一遍）
// 现状：importSqlFile 是「一个文件起一次 mysql.exe」，994 个文件就是 994 次进程启动 + 全部重跑，
// 每次更新光 SQL 就要好几分钟，而这些脚本早就跑过了。
// 做法：在库里留一张 coa_launcher_sql_log，主键 (db_name, sql_file, sha1)
//  —— 库名 + 文件相对路径 + 内容哈希一起认：SQL 内容改过（哈希变了）就重跑，没改过就跳过。
// 表建在 world 库（一定存在），db_name 列区分目标是 acore_characters 还是它的变体库。
// ⚠ 第一次用这套逻辑的玩家库里没有这张表，会把包里所有脚本跑一遍（这一次省不掉，之后才是增量）。
const SQL_LOG_TABLE = 'coa_launcher_sql_log';
const SQL_LOG_BATCH = 20;   // 每 20 条记录写一次：mysqlQuery 走 -e，命令行长度要留余量

function sqlQuote(text) {
  return String(text == null ? '' : text).replace(/\\/g, '\\\\').replace(/'/g, "\\'");
}

async function sha1OfFile(file) {
  const hash = require('node:crypto').createHash('sha1');
  await new Promise((resolve, reject) => {
    fs.createReadStream(file).on('data', chunk => hash.update(chunk)).on('end', resolve).on('error', reject);
  });
  return hash.digest('hex').toUpperCase();
}

function sqlLogKey(dbName, sqlFile, sha1) {
  return `${String(dbName || '').toLowerCase()}|${String(sqlFile || '').replace(/\\/g, '/').toLowerCase()}|${String(sha1 || '').toUpperCase()}`;
}

async function ensureSqlLogTable(serverRoot, conn) {
  await mysqlQuery(serverRoot, [
    `CREATE TABLE IF NOT EXISTS \`${SQL_LOG_TABLE}\` (`,
    '  `db_name` VARCHAR(64) NOT NULL,',
    '  `sql_file` VARCHAR(255) NOT NULL,',
    '  `sha1` CHAR(40) NOT NULL,',
    '  `applied_on` TIMESTAMP NOT NULL DEFAULT CURRENT_TIMESTAMP,',
    '  PRIMARY KEY (`db_name`, `sql_file`, `sha1`)',
    ") ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COMMENT='启动器更新包 SQL 导入记录（内容改了哈希就变，会重新导）'",
  ].join('\n'), conn);
}

async function readSqlLogTable(serverRoot, conn) {
  const raw = await mysqlQuery(serverRoot, `SELECT db_name, sql_file, sha1 FROM \`${SQL_LOG_TABLE}\``, conn);
  const applied = new Set();
  for (const line of String(raw || '').split(/\r?\n/)) {
    if (!line.trim()) continue;
    const [dbName, sqlFile, sha1] = line.split('\t');
    if (!sqlFile || !sha1) continue;
    applied.add(sqlLogKey(dbName, sqlFile, sha1));
  }
  return applied;
}

async function writeSqlLogTable(serverRoot, conn, rows) {
  if (!rows.length) return;
  const values = rows.map(row => `('${sqlQuote(row.db)}','${sqlQuote(row.file)}','${sqlQuote(row.sha)}')`).join(',');
  await mysqlQuery(serverRoot, `INSERT IGNORE INTO \`${SQL_LOG_TABLE}\` (db_name, sql_file, sha1) VALUES ${values}`, conn);
}

//By leewheel 2026年11月7日 数据库脚本导入的硬规则（老大 2026-11-07 明确要求）：
//  ① 补丁包 server\SQL\<库名>\ 下所有 .sql 必须全部导入，一个都不许漏；
//  ② 任何一份失败、库不存在、目录名非法，立即抛错中止更新，绝不“记警告继续”；
//  ③ 连不上数据库也中止 —— 文件已换完、库没导，等于把服务端弄坏（上一个包就是这么起不来的）。
async function importSqlTree(serverRoot, sqlRoot, { onLine = () => {}, warnings = [], conns = null, waitMs = 120000, onPlan = () => {}, onFileStart = () => {}, onFileDone = () => {} } = {}) {
  const done = [];
  const failures = [];
  const probeConn = conns ? (conns.world || conns.auth || conns.characters) : null;
  const ready = await waitForMysql(serverRoot, { onLine, conn: probeConn, timeoutMs: waitMs });
  if (!ready) {
    let last = '';
    try { await mysqlQuery(serverRoot, 'SELECT 1', probeConn); } catch (error) { last = String(error.message).split(/\r?\n/).filter(Boolean).pop(); }
    const mine = readMysqlIni(serverRoot);
    //By leewheel 2026年11月11日 这里原来兜底写的是那个客户端配置里的地址，玩家看到不知道去改哪里。
    // 数据库地址的权威来源是 Server\my.ini（端口）与 configs\worldserver.conf（用户、库名），文案就说这两个。
    const where = probeConn
      ? `${probeConn.host}:${probeConn.port}（用户 ${probeConn.user}）`
      : `Server\\my.ini 里的端口（${mine ? mine.port : '没读到'}）`;
    //By leewheel 2026年11月9日 这句话以前写“文件未提交”——是错的：走到 SQL 这一步，Server / Client 的文件
    // **已经替换完了**。留着错的提示，会让人以为服务器没被动过，反而更危险。
    throw new Error(`连不上数据库 ${where}：${last}。更新中止：数据脚本一个都没导（Server / Client 的文件已经替换，重新更新会接着导）`);
  }
  const entries = await fsp.readdir(sqlRoot, { withFileTypes: true }).catch(() => []);
  const databases = entries.filter(entry => entry.isDirectory());
  const loose = entries.filter(entry => entry.isFile() && /\.sql$/i.test(entry.name));

  // 先出清单：这次要导哪些脚本、导进哪个库
  const plan = [];
  //By leewheel 2026年11月7日 如果包里同时给了变体库目录（acore_characters_dawnrise 等），
  // 说明每个库的补丁是分别算出来的，主库目录只导主库，不再自动套到变体库（否则同一份会导两遍）。
  const dbNames = databases.map(entry => entry.name.toLowerCase());
  const hasVariantDir = name => dbNames.some(other => other !== name.toLowerCase() && other.startsWith(name.toLowerCase() + '_'));
  for (const entry of databases) {
    const database = entry.name;
    if (!DATABASE.test(database)) throw new Error(`SQL 目录名不是合法库名：${database}（补丁包结构错误，更新中止）`);
    const conn = connForDatabase(conns, database);
    const targets = [database];
    if (!hasVariantDir(database)) {
      const family = database.replace(/_(auth|characters|world)$/i, '');
      const siblings = await mysqlQuery(serverRoot, `SELECT SCHEMA_NAME FROM information_schema.SCHEMATA WHERE SCHEMA_NAME LIKE '${family}\\_%'`, conn).catch(() => '');
      for (const name of String(siblings).split(/\r?\n/).map(item => item.trim()).filter(Boolean)) {
        if (!name.toLowerCase().startsWith(database.toLowerCase())) continue;
        if (name !== database) targets.push(name);
      }
    }
    for (const target of targets) {
      const exists = await mysqlQuery(serverRoot, `SELECT SCHEMA_NAME FROM information_schema.SCHEMATA WHERE SCHEMA_NAME='${target}'`, conn).catch(() => '');
      if (!exists) throw new Error(`数据库 ${target} 不存在：${database} 目录下的脚本无处可导（不自动建库，避免导错地方）。更新中止`);
      //By leewheel 2026年11月10日 排序从字典序改成“数字优先”（见 naturalCompare 的说明）：
      // 78_…99_ 必须排在 100_…113_ 之前，否则后面的修正脚本会被前面的原始脚本覆盖回去。
      const files = (await walkFiles(path.join(sqlRoot, database))).filter(item => /\.sql$/i.test(item.rel)).sort((a, b) => naturalCompare(a.rel, b.rel));
      for (const item of files) plan.push({ database: target, file: item.rel, full: item.file, conn });
    }
  }
  for (const entry of loose.sort((a, b) => a.name.localeCompare(b.name, 'en'))) {
    plan.push({ database: '', file: entry.name, full: path.join(sqlRoot, entry.name), conn: probeConn });
  }
  //By leewheel 2026年11月7日 完整性核对：包里的每个 .sql 都必须出现在导入计划里，否则更新中止。
  // 这一条就是防“包里有脚本、启动器没导”的静默遗漏。
  const planned = new Set(plan.map(item => path.resolve(item.full).toLowerCase()));
  const onDisk = (await walkFiles(sqlRoot)).filter(item => /\.sql$/i.test(item.rel));
  for (const item of onDisk) {
    if (!planned.has(path.resolve(item.file).toLowerCase())) {
      throw new Error(`补丁包里的数据脚本没被排进导入计划：${path.relative(sqlRoot, item.file)}。更新中止`);
    }
  }
  if (!plan.length && onDisk.length) throw new Error(`补丁包里有 ${onDisk.length} 个数据脚本，但一个都没排进导入计划。更新中止`);

  //By leewheel 2026年12月1日 已导入过滤（规则见 SQL_LOG_TABLE 那段说明）：
  // 记录表读不出来（老库没权限建表、表结构被人改过）不能把更新卡死 —— 退回「全部导入」，
  // 慢一点但结果一定对，同时给一条警告让人知道为什么这次没省时间。
  const logConn = (conns && conns.world) || probeConn;
  let appliedSet = new Set();
  let logReady = false;
  try {
    await ensureSqlLogTable(serverRoot, logConn);
    appliedSet = await readSqlLogTable(serverRoot, logConn);
    logReady = true;
  } catch (error) {
    const reason = String(error?.message || error).split(/\r?\n/)[0];
    warnings.push(`导入记录表不可用（${reason}），本次会把所有脚本跑一遍`);
    onLine(`⚠ 导入记录表不可用（${reason}），本次全部导入`);
  }

  const sha1Cache = new Map();
  const skipped = [];
  const todo = [];
  for (const item of plan) {
    if (!logReady) { todo.push(item); continue; }
    let sha1 = sha1Cache.get(item.full);
    if (!sha1) {
      sha1 = await sha1OfFile(item.full);
      sha1Cache.set(item.full, sha1);
    }
    if (appliedSet.has(sqlLogKey(item.database, item.file, sha1))) { skipped.push(item); continue; }
    item.sha1 = sha1;
    todo.push(item);
  }
  if (skipped.length) {
    onLine(`已导入过 ${skipped.length} 个数据脚本，本次跳过；需要导入 ${todo.length} 个`);
  }
  //By leewheel 2026年12月1日 第二个参数把「跳过多少个」带给界面：
  // 全跳过时 plan 是空的，界面只看到「准备导入 0 个」会以为出错了。
  onPlan(todo.map(item => ({ database: item.database, file: item.file })), { skipped: skipped.length, planned: plan.length, logReady });

  const total = todo.length;
  // 记录攒着批量写：一条一个 INSERT 会变成又一轮 994 次进程启动，白省
  const logQueue = [];
  const flushLog = async () => {
    if (!logReady || !logQueue.length) return;
    const batch = logQueue.splice(0, logQueue.length);
    try { await writeSqlLogTable(serverRoot, logConn, batch); }
    catch (error) {
      const reason = String(error?.message || error).split(/\r?\n/)[0];
      warnings.push(`导入记录写入失败（下次会重导这几个）：${reason}`);
    }
  };
  for (let index = 0; index < total; index++) {
    const item = todo[index];
    const label = `${item.database ? `${item.database}/` : ''}${item.file}`;
    const started = Date.now();
    onFileStart({ ...item, index: index + 1, total, label });
    onLine(`导入 ${label}（${index + 1}/${total}）`);
    try {
      await importSqlFile(serverRoot, item.full, item.database, item.conn);
    } catch (error) {
      const ms = Date.now() - started;
      const reason = String(error?.message || error).split(/\r?\n/)[0];
      failures.push({ database: item.database, file: item.file, error: reason });
      onFileDone({ database: item.database, file: item.file, label, ok: false, ms, error: reason, index: index + 1, total });
      onLine(`✗ ${label}：${reason}`);
      //By leewheel 2026年11月7日 失败必须中断：继续导后面的只会让库停在半更新状态，服务端起不来。
      const failure = new Error(`数据脚本导入失败：${label} —— ${reason}（本次更新已中止，已导入 ${done.length}/${total} 份）`);
      failure.code = 'SQL_FAILED';
      failure.sqlFailures = failures;
      failure.done = done;
      throw failure;
    }
    const ms = Date.now() - started;
    done.push(label);
    //By leewheel 2026年12月1日 导成功才登记：失败的那条不记，下次还会重试
    if (logReady) {
      logQueue.push({ db: item.database || '', file: item.file.replace(/\\/g, '/'), sha: item.sha1 || '' });
      if (logQueue.length >= SQL_LOG_BATCH) await flushLog();
    }
    onFileDone({ database: item.database, file: item.file, label, ok: true, ms, index: index + 1, total });
    onLine(`✓ ${label}（${index + 1}/${total}）`);
  }
  await flushLog();
  done.failures = failures;
  done.skipped = skipped.map(item => ({ database: item.database, file: item.file }));
  done.plan = todo.map(item => ({ database: item.database, file: item.file }));
  return done;
}

// 兼容旧接口：把一个目录里的 *.sql 依次导入
async function importSql(serverRoot, folder, { onLine = () => {} } = {}) {
  const names = (await fsp.readdir(folder)).filter(name => /\.sql$/i.test(name)).sort((a, b) => a.localeCompare(b, 'en'));
  const done = [];
  for (const name of names) {
    onLine(`导入 ${name} …`);
    await importSqlFile(serverRoot, path.join(folder, name));
    done.push(name);
    onLine(`✓ ${name}`);
  }
  return done;
}

//By leewheel 2026年11月4日 被覆盖文件的【单一】快照：.coa-launcher\pre-update\，每次更新前整目录清空，
// 只保留最近一次更新覆盖掉的东西（不按日期堆，符合老大要求）。
async function clearSnapshot(root) {
  const dir = path.join(root, SNAPSHOT);
  await fsp.rm(dir, { recursive: true, force: true }).catch(() => {});
  return dir;
}
function snapshotWriter(root, dir) {
  let saved = 0;
  return {
    get saved() { return saved; },
    async beforeOverwrite(file) {
      try {
        const rel = path.relative(root, file);
        if (!rel || rel.startsWith('..') || path.isAbsolute(rel)) return;
        const target = path.join(dir, rel);
        await fsp.mkdir(path.dirname(target), { recursive: true });
        await fsp.copyFile(file, target);
        saved++;
      } catch {}
    },
  };
}

// ---------------------------------------------------------------- 一次更新的编排
// options: { root, world(解压目录), serverRoot, clientRoot, onPhase, onLine, importSqlFiles, conns, waitMs }
// conns：worldserver.conf 里读出来的三条连接串（readDbConfig），决定 SQL 导到哪个库
//By leewheel 2026年11月8日 装完自检：不核对“文件真的换成包里的了”，就敢写“更新成功”——
// 上一个包把服务端弄坏却没人发现，就是缺这一步（老大 2026-11-08 要求）。
// 规则：包里 Server\ / Configs\ / Client\ / Runtime\ / CoA-Bots\ / mpq\ 的每一个文件，
// 落到目标位置后必须存在且**字节数一致**；worldserver.exe / authserver.exe 再加一道 md5 硬核对。
// 跑完返回 { checked, problems, hashes }：problems 非空 = 这次更新不算成功。
async function fileMd5(file) {
  return new Promise((resolve, reject) => {
    const hash = require('node:crypto').createHash('md5');
    require('node:fs').createReadStream(file)
      .on('data', chunk => hash.update(chunk))
      .on('end', () => resolve(hash.digest('hex')))
      .on('error', reject);
  });
}

async function verifyInstalled({ folder, root, serverRoot, clientRoot }) {
  const content = await contentRoot(folder);
  const problems = [];
  let checked = 0;
  const hashes = {};
  // 每个归位目标照着 applyUpdate 的实际规则来写，规则不一致的核对等于没核对
  const areas = [];
  const configsFrom = await findDir(content, ['Configs']);
  const serverFrom = await findDir(content, ['Server']);
  if (serverFrom) areas.push({
    label: 'Server', from: serverFrom, to: serverRoot,
    //By leewheel 2026年11月9日 顶层 configs\ 是“后写、优先”的那一份：包里的 server\configs\* 会被它整个盖掉，
    // 所以核对时不能拿 server\configs 里的旧内容去比最终落地的文件 —— 那样只会得到“大小不一致”的假失败。
    skip: rel => /^sql(\/|$)/i.test(rel) || (!!configsFrom && /^configs(\/|$)/i.test(rel)),
  });
  if (configsFrom) areas.push({ label: 'Configs', from: configsFrom, to: path.join(serverRoot, 'configs') });
  const clientFrom = await findDir(content, ['Client']);
  if (clientFrom) areas.push({
    label: 'Client', from: clientFrom, to: clientRoot,
    // data\mpq 是“注入进补丁档”的条目、data\dbc 是“注入进 MPQ + 拷进服务端 ClientData”，
    // 这两类在客户端目录里本来就不该出现同名文件，不能按普通文件核对。
    //By leewheel 2026年12月9日 加上 mapblp：那是 BLP 工具工作区，applyUpdate 已经不复制它，
    // 核对就必须同样跳过，否则包内残留 Mapblp 时又会报「目标位置没有这个文件」把整次更新判死。
    skip: rel => /^data\/(mpq|dbc)(\/|$)/i.test(rel) || /^mapblp(\/|$)/i.test(rel),
  });
  for (const name of ['Runtime', 'CoA-Bots']) {
    const from = await findDir(content, [name]);
    if (from) areas.push({
      label: name, from, to: path.join(root, name),
      //By leewheel 2026年12月1日 仪表盘（CoA-Bots\Tools\Dashboard）的**运行数据**不参与核对，也绝不该进包：
      // 这些 json 在玩家机器上由面板持续改写（历史曲线、等级分布、性能、拍卖历史、PvP…），
      // 包内那份只是打包那一刻的快照 → 比大小必然不一致 → 整次更新被中止，
      // 后面的导入数据库、写入配置、起服一步都没执行。
      // 实弹（2026-12-01 玩家反馈「今儿更新后看不到机器人」）：包内带了 perf/history/levels/xp-history 四个，
      // 核对报「文件落地核对没通过（共 4 处）… 更新中止」，玩家面板全是 0。
      // 这里做兜底：即使以后又把运行数据打进包，也不会因为它们在玩家那边被写过而卡死更新。
      skip: rel => /(^|\/)dashboard\.json$/i.test(rel)
        || /(^|\/)(baseline|history|levels|kills|pvp|xp-history)\.json$/i.test(rel)
        || /(^|\/)dashboard\/data(\/|$)/i.test(rel),
    });
  }
  const mpqFrom = await findDir(content, ['mpq']);
  //By leewheel 20261202 整档分发的档落地后会被 DBC 阶段合法改写，核对只判「没变小」。
  // MPQ 注入是「只追加不回收」：往里塞一条 DBC，hash 表/block 表跟着扩，档只会变大。
  // 原来的判据是「大小必须相等」，于是只要本次包里有 dbc 变化、而 mpq\ 又带了同一个档，
  // 核对就必然报假失败并把整次更新判死（2026-12-02 实弹：patch-ZZN.mpq 41,814,635 → 41,860,637）。
  // 真正验「整档有没有落地」的核对已经挪到 applyUpdate 里、紧跟拷贝的那一刻（那时还没注入，比的是真值），
  // 这里只兜一道底：变小 = 拷贝被跳过或被回滚，一律算失败。
  if (mpqFrom) areas.push({ label: 'mpq', from: mpqFrom, to: path.join(clientRoot, 'Data'), only: /\.mpq$/i, growOk: true });
  //By leewheel 20261202 资料站也照实际归位规则核一遍：包内 coa-data\** → <根>\coa-data\**。
  // 玩家侧没有任何东西会改写这棵树，所以照常走大小 + md5 全量核对，不做任何 skip。
  const coaDataFrom = await findDir(content, ['coa-data', 'coa_data', 'coadata']);
  if (coaDataFrom) areas.push({ label: 'coa-data', from: coaDataFrom, to: path.join(root, 'coa-data') });

  //By leewheel 2026年11月17日 服务端 ClientData\dbc\ 下的文件，安装时会被 DBC 阶段用“客户端那份”再盖一次。
  // 所以核对的基准必须是**客户端负载**，不能拿包内 server\clientdata 的副本 —— 那份只是“先落地一次的旧拷贝”。
  // 实弹（2026-11-17 玩家全服卡住）：11.16 包只更新了客户端 Spell.dbc（256,874,968），
  // 服务端副本还是 11.15 的（256,874,954），装完 DBC 阶段写成新版 → 拿旧副本一比就报
  // 「Server/clientdata/dbc/spell.dbc：大小不一致（包内 256874954 ≠ 目标 256874968）。更新中止」，
  // 每个玩家都会卡在这一步，重试多少次都一样。
  //By leewheel 20261206 老大 2026-12-06 定案后，「客户端负载」的位置变了：
  // DBC 唯一落点是 client\data\mpq\<档名.mpq>\DBFilesClient\<表名>.dbc，
  // client\data\dbc\ 已废除（applyUpdate 里出现该目录直接中止更新）。
  // 所以这里改成从 mpq\ 通道收集：只认归档内部路径第一段是 DBFilesClient、后缀 .dbc 的条目。
  const dbcPayload = new Map();
  if (clientFrom) {
    const mpqRootForDbc = path.join(clientFrom, 'data', 'mpq');
    if (fs.existsSync(mpqRootForDbc)) {
      for (const entry of await walkFiles(mpqRootForDbc)) {
        const parts = entry.rel.split(path.sep);
        if (parts.length < 2) continue;
        const at = parts.findIndex(p => /\.mpq$/i.test(p));
        if (at < 0 || parts.length <= at + 2) continue;
        if (parts[at + 1].toLowerCase() !== 'dbfilesclient') continue;
        const name = parts[parts.length - 1].toLowerCase();
        if (name.endsWith('.dbc') && !dbcPayload.has(name)) dbcPayload.set(name, { file: entry.file, rel: entry.rel });
      }
    }
  }

  //By leewheel 20261206 DBC 双发布核对（老大 2026-12-06 定案，落点见 applyUpdate 的 mpq-entries 段）：
  // client\data\mpq\<档名.mpq>\DBFilesClient\ 里的每一张表，服务端 <DataDir>\dbc\ 下都必须有字节一致的副本。
  // 以前这段扫的是 client\data\dbc\（已废除的目录），现在改成扫 mpq\ 通道 —— 否则核对永远空转，
  // 「只发客户端、服务端留旧表」的包能一路装完还报成功（这正是 2026-12-06 之前的状态）。
  if (clientFrom) {
    const dbcLayout = serverLayout(serverRoot);
    const serverDbcDir = path.join(serverRoot, ...String(dbcLayout.data || 'ClientData').split('/'), 'dbc');
    for (const [name, entry] of dbcPayload) {
      const table = path.basename(entry.rel);
      //By leewheel 2026年11月26日 与 applyDbcTree 同步：服务端落点是平铺的 dbc\<表名>.dbc，
      // 不带 MPQ 档名子目录，否则核对会在子目录里找到副本、却和服务端真正读的位置不是一处。
      const target = path.join(serverDbcDir, table);
      const label = path.relative(serverRoot, target);
      const src = await fsp.stat(entry.file).catch(() => null);
      const dst = await fsp.stat(target).catch(() => null);
      checked++;
      if (!src) { problems.push(`DBC 双发布：包里的 ${table} 读不到`); continue; }
      if (!dst) { problems.push(`DBC 双发布缺服务端副本：${table} 应落在 ${label}，实际不存在`); continue; }
      if (src.size !== dst.size) { problems.push(`DBC 双发布：${table} 服务端副本大小不一致（客户端负载 ${src.size} ≠ ${label} ${dst.size}）`); continue; }
      try {
        if (await fileMd5(entry.file) !== await fileMd5(target)) problems.push(`DBC 双发布：${table} 服务端副本 md5 不一致（${label}）`);
      } catch (error) {
        problems.push(`DBC 双发布：${table} md5 计算失败（${error.message}）`);
      }
    }
  }

  for (const area of areas) {
    for (const item of await walkFiles(area.from)) {
      const rel = item.rel.split(path.sep).join('/');
      if (area.skip && area.skip(rel)) continue;
      if (area.only && !area.only.test(path.basename(item.file))) continue;
      const target = path.join(area.to, item.rel);
      // 同名的客户端 DBC 就是最终会落在服务端的那一份
      const payloadEntry = area.label === 'Server' && /^clientdata\/dbc\//i.test(rel)
        ? dbcPayload.get(path.basename(item.file).toLowerCase())
        : null;
      const payload = payloadEntry ? payloadEntry.file : '';
      const source = payload || item.file;
      const sourceLabel = payload ? '客户端负载' : '包内';
      const src = await fsp.stat(source).catch(() => null);
      const dst = await fsp.stat(target).catch(() => null);
      checked++;
      if (!src) { problems.push(`${area.label}/${rel}：包里的源文件读不到`); continue; }
      if (!dst) { problems.push(`${area.label}/${rel}：目标位置没有这个文件`); continue; }
      if (area.growOk ? dst.size < src.size : src.size !== dst.size) {
        const how = area.growOk ? '比包内小（整档没落地或被回滚）' : '大小不一致';
        problems.push(`${area.label}/${rel}：${how}（${sourceLabel} ${src.size} ≠ 目标 ${dst.size}）`);
        continue;
      }
      // 两个服务端可执行文件是“能不能起来”的关键，字节数一样也要再核一次内容
      if (area.label === 'Server' && /^(worldserver|authserver)\.exe$/i.test(rel)) {
        try {
          const [a, b] = [await fileMd5(source), await fileMd5(target)];
          hashes[rel.toLowerCase()] = b;
          if (a !== b) problems.push(`${area.label}/${rel}：md5 不一致（${sourceLabel} ${a.slice(0, 12)}… ≠ 目标 ${b.slice(0, 12)}…）`);
        } catch (error) {
          problems.push(`${area.label}/${rel}：md5 计算失败（${error.message}）`);
        }
      } else if (payload) {
        //By leewheel 2026年11月17日 DBC 同尺寸不同内容也要抓：11.15 的 itemrandomproperties.dbc
        // 服务端旧副本与客户端那份一模一样长（1,263,571）却不是一个文件，只比大小永远发现不了。
        try {
          if (await fileMd5(payload) !== await fileMd5(target)) problems.push(`${area.label}/${rel}：md5 不一致（客户端负载 ≠ 目标）`);
        } catch (error) {
          problems.push(`${area.label}/${rel}：md5 计算失败（${error.message}）`);
        }
      }
    }
  }
  return { checked, problems, hashes };
}

async function applyUpdate({ root, world, serverRoot, clientRoot, onPhase = () => {}, onLine = () => {}, onPhaseProgress = () => {}, onSqlPlan = () => {}, onSqlFileStart = () => {}, onSqlFileDone = () => {}, importSqlFiles = true, conns = null, waitMs = 120000 }) {
  const folder = await contentRoot(world);
  const result = { server: 0, client: 0, dbc: [], mpq: 0, mpqEntries: 0, sql: [], warnings: [], backup: '' };

  //By leewheel 2026年11月9日 包结构硬校验（自动更新执行面最容易骗人的地方）：
  // 以前一个“什么都没认出来”的压缩包（镜像错误页被存成 zip、别人家的 zip、目录名写错）会一路空跑，
  // 每一步都是 0 个文件，最后照样返回成功 → 记版本号、推进基线、界面写“更新完成”。
  // 玩家以为已经是最新，实际上一个字节都没换。现在顶层认不出任何内容目录，当场判失败。
  {
    //By leewheel 20261202 新增 coa-data：启动器首页「COA 数据信息」那张卡读的是 <根>\coa-data\index.html。
    // 不加进这张清单的话，包里带了 coa-data 也会被当成「认不出的目录」直接跳过，
    // 玩家更新完点开卡片只会看到「还没下载到本机」。
    const CONTENT_DIRS = ['server', 'configs', 'client', 'runtime', 'coa-bots', 'mpq', 'dbc', 'chsspell', 'sql', 'launcher', 'coa-data'];
    const entries = await fsp.readdir(folder, { withFileTypes: true }).catch(() => []);
    const found = entries.filter(entry => entry.isDirectory() && CONTENT_DIRS.includes(entry.name.toLowerCase()));
    if (!found.length) {
      const listed = entries.slice(0, 8).map(entry => entry.name).join('、') || '（空目录）';
      throw new Error(`更新包结构不对：顶层没有 server\\ / client\\ / configs\\ / server\\SQL\\ 等任何内容目录（实际顶层：${listed}）。请确认下载的是 CoA-Update-*.zip，本次更新中止`);
    }
  }

  // 快照：先清空单一目录，再在每次覆盖前写一份
  const snapshotDir = await clearSnapshot(root);
  const snapshot = snapshotWriter(root, snapshotDir);

  // 1) 服务端整棵树（worldserver.exe / *.dll / configs / ClientData 都在这里）
  const serverFrom = await findDir(folder, ['Server']);
  if (serverFrom) {
    onPhase('server');
    //By leewheel 2026年11月4日 server\SQL\ 只用来导库，不能当成普通文件拷进 Server\
    // 注意：这里的 skip 只是“不把这个目录当普通文件拷贝到 Server\”，**SQL 一条都不会少导**，
    // 导库走的是后面单独一步 importSqlTree（step 4），把它当成普通文件拷过去反而会多出一份没人管的副本。
    result.server = await copyTree(serverFrom, serverRoot, { beforeOverwrite: snapshot.beforeOverwrite, skip: rel => /^sql(\/|$)/i.test(rel) });
    onLine(`服务端：${result.server} 个文件已放入 Server\\`);
  }

  // 2) 顶层 configs\ → Server\configs\（晚于 server\ 生效，包里的配置优先）
  const configsFrom = await findDir(folder, ['Configs']);
  if (configsFrom) {
    onPhase('configs');
    const count = await copyTree(configsFrom, path.join(serverRoot, 'configs'), { beforeOverwrite: snapshot.beforeOverwrite });
    onLine(`配置：${count} 个文件已覆盖 Server\\configs\\`);
  }

  // 3) 客户端整棵树（Ascension.exe / Extensions.dll / Data\*.mpq / Interface… 都走这里）
  const clientFrom = await findDir(folder, ['Client']);
  if (clientFrom) {
    onPhase('client');
    //By leewheel 2026年11月30日 老大要求：包内带的插件必须「先删掉旧目录，再复制新版」。
    // 原因：官方把 33 个插件从 Ascension* 改名为 Descension*，只覆盖的话旧的同名目录会留在原地，
    // 里面残留的 .lua/.xml 仍会被客户端当插件读，和新版抢同一套界面。
    // 现在的做法：包内 Interface\AddOns\<插件名>\ 存在同名旧目录 → 整个删掉 → 再由下面的 copyTree 复制。
    // Ascension* 那 32 个在包内只放了一个「[已停用]」的 toc，删掉旧目录后自然变成停用壳，
    // 所以原来「改名挪到 .coa-removed-addons」的兜底逻辑不再需要（保留对更老版本的兼容）。
    await replaceAddonDirs(clientFrom, clientRoot, onLine);
    //By leewheel 2026年11月5日 client\data\mpq\<档名>\<内部路径> 不是普通文件：要注入进 MPQ，不能照抄进 Client\
    result.client = await copyTree(clientFrom, clientRoot, {
      beforeOverwrite: snapshot.beforeOverwrite,
      //By leewheel 2026年12月9日 Mapblp 不是客户端资源，是老大汉化地图时建的工作区，客户端本体不读它
      // （Ascension.exe / Extensions.dll 里 "Mapblp" 0 引用）。repack 的 Client 从 chs 整拷时把它带了进来，
      // 打包又扫进了包，于是每次更新都往玩家客户端里塞几千个工具文件、还要逐个核对。
      // 一律不复制：包里即使带了，也不落到玩家目录。
      skip: rel => /^data\/mpq(\/|$)/i.test(rel) || /^mapblp(\/|$)/i.test(rel),
    });
    onLine(`客户端：${result.client} 个文件已放入 Client\\`);
  }

  // 3d) Runtime / CoA-Bots：机器人仪表盘的两块硬前提。
  //By leewheel 2026年11月8日 老大定（2026-11-08）：仪表盘要求 <根>\Runtime\python\python.exe 与
  // <根>\CoA-Bots\Tools\Dashboard\squidbots.py 同时存在，缺一个主页那张卡都不渲染。
  // 以前这两个目录不在更新包里，从零安装的玩家永远看不到面板 —— 现在随包发到整合包根目录。
  for (const name of ['Runtime', 'CoA-Bots']) {
    const from = await findDir(folder, [name]);
    if (!from) continue;
    onPhase('runtime');
    // dashboard.json 是玩家本地设置（端口、页脚）：已经有的绝不覆盖，只在缺失时补一份默认值
    const count = await copyTree(from, path.join(root, name), {
      beforeOverwrite: snapshot.beforeOverwrite,
      skip: rel => /(^|\/)dashboard\.json$/i.test(rel),
    });
    const settings = path.join(root, name, 'Tools', 'Dashboard', 'dashboard.json');
    if (name === 'CoA-Bots' && !fs.existsSync(settings)) {
      const fallback = path.join(from, 'Tools', 'Dashboard', 'dashboard.json');
      if (fs.existsSync(fallback)) {
        await fsp.mkdir(path.dirname(settings), { recursive: true });
        await fsp.copyFile(fallback, settings);
      }
    }
    result[name.toLowerCase()] = count;
    onLine(`${name}：${count} 个文件已放入 ${name}\\`);
  }

  //By leewheel 20261202 COA 数据信息资料站：整棵树放到启动器 exe 旁边的 coa-data\
  // 为什么不打进启动器自身（不用 extraResources）：启动器是便携单文件版，每次启动都要把内置资源解压一遍，
  // 这棵树 8,000 多个文件、380 MB 左右，打进去启动器会从 377 MB 胀到 760 MB，玩家每次更新还得重下整份。
  // 这里有一处和 Runtime / CoA-Bots 不同：**不做覆盖前快照**。
  // 快照是给「被覆盖的旧文件」留后路的，资料站每个文件都是整份替换，留一份 380 MB 的旧副本毫无意义，
  // 只会把玩家的磁盘再吃掉一倍。
  {
    const coaDataFrom = await findDir(folder, ['coa-data', 'coa_data', 'coadata']);
    if (coaDataFrom) {
      onPhase('coa-data');
      const count = await copyTree(coaDataFrom, path.join(root, 'coa-data'));
      result.coaData = count;
      onLine(`COA 数据信息：${count} 个文件已放入 coa-data\\`);
    }
  }

  //By leewheel 2026年11月30日 旧插件清理：官方 2026-11-29 把 Interface\AddOns\Ascension_* 整批改名成
  // Descension_*（431 个新文件，425 个旧文件同时从官方档里消失）。启动器只覆盖、不删除，玩家客户端里
  // 的旧目录会原地留着，新旧两套同名功能并存 → 重复注册 UI、Lua 报错。
  // 判定很保守：只有「包里带了 Descension_X」且「包里没有 Ascension_X」时，才动玩家侧的 Ascension_X。
  // 我们自己维护的 AscensionUI / Ascension_Warmode 包里也带着，绝不会被误挪。
  // 不直接删：改名挪到客户端根下的 .coa-removed-addons\<时间戳>\，装错了玩家还能自己捞回来。
  if (clientFrom) {
    const pkgAddonRoot = path.join(clientFrom, 'Interface', 'AddOns');
    const pkgAddons = await fsp.readdir(pkgAddonRoot, { withFileTypes: true }).catch(() => []);
    const pkgDirs = pkgAddons.filter(e => e.isDirectory()).map(e => e.name);
    if (pkgDirs.length) {
      const pkgLower = new Set(pkgDirs.map(n => n.toLowerCase()));
      const legacyNames = [];
      for (const dir of pkgDirs) {
        if (!/^Descension/i.test(dir)) continue;
        const legacy = 'Ascension' + dir.slice('Descension'.length);
        if (pkgLower.has(legacy.toLowerCase())) continue;   // 包里还带着它，说明是正常插件，不动
        legacyNames.push(legacy);
      }
      if (legacyNames.length) {
        const addonDir = path.join(clientRoot, 'Interface', 'AddOns');
        const bin = path.join(clientRoot, '.coa-removed-addons', new Date().toISOString().replace(/[:.]/g, '-'));
        const removed = [];
        for (const name of legacyNames) {
          const target = path.join(addonDir, name);
          if (!fs.existsSync(target)) continue;
          try {
            await fsp.mkdir(bin, { recursive: true });
            await fsp.rename(target, path.join(bin, name));
            removed.push(name);
          } catch (error) {
            onLine(`旧插件 ${name} 移动失败（可能被游戏占用）：${error.message}`);
          }
        }
        if (removed.length) {
          onLine(`旧插件：${removed.length} 个 Ascension_* 已挪到 .coa-removed-addons\\（官方已改名 Descension_*，留着会重复注册界面）`);
        }
      }
    }
  }
  //End By leewheel

  // 3c) MPQ 内部条目补丁：client\data\mpq\<档名.mpq>\<内部路径> → 注入 Client\Data\<档名.mpq> 的同名条目。
  // 只发变了的那几条（一个 292MB 的 enUS 档，实际改动可能只有一个 0.5MB 的 lua）。
  //By leewheel 2026年11月7日 三条硬规则：① 支持多级档路径（enUS\xxx.MPQ）；
  // ② 母本有、玩家档没有的新条目必须能新增（allowCreate），否则新 DBC/新贴图永远到不了玩家；
  // ③ 任何一条注入失败都中止更新，绝不静默跳过（这就是“包里有文件、玩家却没有”的根因）。
  const mpqPatchRoot = clientFrom ? path.join(clientFrom, 'data', 'mpq') : '';
  //By leewheel 2026年11月8日 老家底清理：v3~v10 曾把地图档 patch-ZZZ.mpq 整档发给玩家，
  // 而 ZZZ 的加载优先级最高，会盖住本包注入到 ZZN / ZZM 的同名条目（地图贴图、AreaTable）。
  // 本包已改成“把 ZZZ 的内容拆进 ZZN / ZZM”，所以玩家那边那份 ZZZ 必须让位：
  // 只改名成 .old（绝不删除，玩家可手动改回来），且仅当本包自己不再提供 ZZZ 时才动手。
  const packageHasZzz = fs.existsSync(path.join(folder, 'mpq', 'patch-ZZZ.mpq'))
    || (clientFrom ? fs.existsSync(path.join(clientFrom, 'data', 'mpq', 'patch-ZZZ.mpq')) : false);
  const legacyZzz = path.join(clientRoot, 'Data', 'patch-ZZZ.mpq');
  if (!packageHasZzz && fs.existsSync(legacyZzz)) {
    try {
      await fsp.rename(legacyZzz, `${legacyZzz}.old`);
      onLine('旧地图档 Data\\patch-ZZZ.mpq 已改名为 .old：避免它盖住本次注入到 ZZN / ZZM 的地图内容（需要恢复就把 .old 去掉）');
    } catch (error) {
      throw new Error(`旧地图档 patch-ZZZ.mpq 改名失败（可能被客户端占用，请先完全退出游戏）：${error.message}。更新中止`);
    }
  }
  //By leewheel 2026年11月30日 整档 MPQ 分发：<包>\mpq\*.mpq → Client\Data\*.mpq。
  // 为什么要这条通道：官方会新增客户端本体里根本没有的档（2026-11-29 的 patch-ZZZW / patch-ZZZT），
  // 它们没法用下面的“条目注入”——目标档不存在，openArchive 直接失败，注入永远到不了玩家。
  // 只挑 .mpq 后缀，包内其它文件一概不碰；同名档直接覆盖（官方整档比玩家手里那份权威）。
  // 核对函数 collectCheckAreas 里早就有这条区域的判定（1248 行），这里是补上安装侧的实现。
  const wholeMpqFrom = await findDir(folder, ['mpq']);
  if (wholeMpqFrom) {
    onPhase('mpq-whole');
    const count = await copyTree(wholeMpqFrom, path.join(clientRoot, 'Data'), {
      beforeOverwrite: snapshot.beforeOverwrite,
      only: /\.mpq$/i,
    });
    //By leewheel 20261202 拷完就地核一遍，**趁 DBC 注入还没发生**。
    // 为什么必须在这里核：DBC 阶段按铁律把改过的表注入 patch-ZZN.mpq，注入是「只追加不回收」，
    // 档必然变大；等全部步骤跑完再核，目标大小早已不等于包内那份，核对只能报假失败
    // （2026-12-02 实弹：卡在 99%，「mpq/patch-ZZN.mpq：大小不一致（包内 41814635 ≠ 目标 41860637）」）。
    // 在拷贝完成的这一刻比，才是真正在验「整档分发有没有落地」。
    if (count) {
      const missed = [];
      for (const entry of await walkFiles(wholeMpqFrom)) {
        if (!/\.mpq$/i.test(path.basename(entry.file))) continue;
        const target = path.join(clientRoot, 'Data', entry.rel);
        const [src, dst] = [await fsp.stat(entry.file).catch(() => null), await fsp.stat(target).catch(() => null)];
        if (!dst) missed.push(`${entry.rel.split(path.sep).join('/')}：目标位置没有这个档`);
        else if (!src || src.size !== dst.size) missed.push(`${entry.rel.split(path.sep).join('/')}：大小不一致（包内 ${src ? src.size : '读不到'} ≠ 目标 ${dst.size}）`);
      }
      if (missed.length) throw new Error(`整档 MPQ 落地核对没通过（共 ${missed.length} 处）：${missed.slice(0, 5).join('；')}${missed.length > 5 ? ' …' : ''}。更新中止`);
      result.mpq = count;
      onLine(`MPQ 整档：${count} 个档已放入 Client\\Data\\（客户端本体没有的新档只能这样带）`);
    }
  }

  if (mpqPatchRoot && fs.existsSync(mpqPatchRoot)) {
    onPhase('mpq-entries');
    const groups = await collectMpqPatchGroups(mpqPatchRoot);
    //By leewheel 2026年11月8日 注入补丁档要“看得见走到哪一条”：原来整个阶段只发一次 phase，
    // 界面进度条从 70% 直接干等到 85%，玩家以为卡死了。这里先数总条数，每注入一条报一次。
    const mpqTotal = groups.reduce((sum, group) => sum + group.files.length, 0);
    let mpqDone = 0;
    onPhaseProgress('mpq-entries', 0, mpqTotal);
    for (const group of groups) {
      const target = path.join(clientRoot, 'Data', ...group.archiveRel.split('/'));
      //By leewheel 2026年12月2日 修复 bug_163（2026-12-02 全服更新失败实弹）：
      // 注入目标档不在 Data\ 下，不等于「客户端没有这份资源」。最典型的是 Data\zhCN\：
      // 整合包为了不加载旧中文 DBC，把整个 zhCN 改名成 zhCN.disabled，文字包在玩家那里一直躺在
      // Data\zhCN.disabled\ 里，要等「开游戏」那一刻才搬回 Data\zhCN\。可更新包里偏偏带了
      // client\data\mpq\zhCN\patch-zhCN-3.MPQ 的条目补丁 → 这里找不到目标档 → 整次更新中止，
      // 玩家只能看到「更新失败」。所以找不到时到 .disabled 里再找一次：
      //   ① 找到了：把整档搬回原位（只搬不删，和 ensureChineseText 同一套规则），就地注入；
      //   ② 找到了但语言目录本身被关掉（*.disabled）：跳过并记一条，绝不因此中止整包；
      //   ③ 真找不到：仍然中止 —— 那是更新包自己的错，静默跳过会变成「包里有、玩家没有」。
      let workTarget = target;
      if (!fs.existsSync(workTarget)) {
        const parent = path.dirname(target);
        const disabledParent = `${parent}.disabled`;
        const disabledFile = path.join(disabledParent, path.basename(target));
        if (fs.existsSync(disabledFile)) {
          try {
            await fsp.mkdir(parent, { recursive: true });
            await fsp.rename(disabledFile, target);
            result.warnings.push(`${group.archiveRel} 原本在 ${path.basename(disabledParent)}\\ 里已停用，已搬回 Data\\${path.basename(parent)}\\ 再注入`);
          } catch (error) {
            throw new Error(`补丁档 ${group.archiveRel} 在已停用目录里，搬回时失败（可能被客户端占用，请先完全退出游戏）：${error.message}。更新中止`);
          }
        } else if (fs.existsSync(disabledParent)) {
          onLine(`跳过 ${group.archiveRel}：语言目录 ${path.basename(disabledParent)} 已停用，客户端不加载它`);
          result.warnings.push(`${group.archiveRel} 未注入：Data\\${path.basename(disabledParent)} 已停用`);
          continue;
        }
      }
      if (!fs.existsSync(workTarget)) throw new Error(`补丁档不存在，无法注入：${group.archiveRel}。更新中止`);
      //By leewheel 2026年12月8日 分批注入：一次性把 1599 条塞进 patch-ZZM.mpq 会把归档写坏
      // （实测 hiBlockPos 跑到 blockPos 前面，客户端整档读不到，中文地图与光标全丢）。
      // 改成每批 80 条，逐批校验；同时新增的条目要登记进 (listfile)，否则按名字索引找不到。
      const items = [];
      for (const item of group.files) items.push({ arcName: item.arcName, content: await fsp.readFile(item.file) });
      const MpqBatchSize = 80;
      const addedArcNames = [];
      //By leewheel 2026年12月9日 逐条核验：内容相同的**不替换**（老大 2026-12-09 定案）。
      // injectMany 现在会先读档里现有字节逐字节比对，相同就原样跳过，只把"真变了"的写进去。
      // 这里统计三个数：unchanged（内容没变、一个字没写）/ replaced（真的重写）/ created（新增）。
      let mpqUnchanged = 0, mpqReplaced = 0, mpqCreated = 0;
      for (let offset = 0; offset < items.length; offset += MpqBatchSize) {
        const batch = items.slice(offset, offset + MpqBatchSize);
        const outcome = mpq.injectMany(workTarget, batch, { allowCreate: true, compress: true });
        for (const one of outcome.results) {
          if (!one.ok) throw new Error(`${group.archiveRel} 注入 ${one.arcName} 失败：${one.message || one.reason}。更新中止`);
          if (one.created) addedArcNames.push(one.arcName);
          if (one.unchanged) {
            mpqUnchanged++;
          } else if (one.created) {
            mpqCreated++;
            result.mpqEntries = (result.mpqEntries || 0) + 1;
            onLine(`注入 ${group.archiveRel} ← ${one.arcName}（新增，${(one.size / 1024).toFixed(0)} KB）`);
          } else {
            mpqReplaced++;
            result.mpqEntries = (result.mpqEntries || 0) + 1;
            onLine(`注入 ${group.archiveRel} ← ${one.arcName}（内容有变，重写，${(one.size / 1024).toFixed(0)} KB）`);
          }
          mpqDone++;
          onPhaseProgress('mpq-entries', mpqDone, mpqTotal);
        }
      }
      if (mpqUnchanged) {
        onLine(`${group.archiveRel} 核验完成：${mpqUnchanged} 条内容与档内一致，已跳过不替换`
          + (mpqReplaced + mpqCreated ? `；${mpqReplaced} 条重写、${mpqCreated} 条新增` : '（本档无需改动）'));
      }
      result.mpqSkipped = (result.mpqSkipped || 0) + mpqUnchanged;
      //End By leewheel
      //By leewheel 2026年12月9日 新注入的条目必须登记进 (listfile)，否则 Ladik 这类工具会把它们
      // 当成“没有路径的文件”显示在归档根目录（老大实弹：patch-ZZM.mpq 更新后根目录多出
      // `Interface\Cursor\UnableRepeatableQuest2.blp` / `4.blp` 两个文件，就因为它们没进名单）。
      // 上一次事故（listfile 被写成只剩 8 条）的根因不是“该不该写”，而是旧实现拿一份**残缺的名字集**
      // 去覆盖整表：档里没有 listfile → base 为空 → 只把本次新增的 8 条写进去，原有 4635 条就此失名。
      // 现在 appendToListfile 里有安全门：名单必须能覆盖档内**每一个文件条目**，覆盖不全就整份拒写
      // （归档一字不改），所以只要档里已有一份完整 listfile，这次补登就是“原有全部 + 本次新增”，安全。
      // 客户端找文件靠哈希表，不看 listfile；登记与否都不影响读取，登记是为了让归档“看得见、数得清”。
      if (addedArcNames.length) {
        try {
          const reg = mpq.appendToListfile(workTarget, addedArcNames);
          if (reg.ok) {
            onLine(`${group.archiveRel} 新增 ${reg.added} 条并登记 (listfile)（清单共 ${reg.total} 条）`);
          } else {
            result.warnings.push(`${group.archiveRel} 新增 ${addedArcNames.length} 条，(listfile) 登记被安全门挡下（${reg.error || reg.reason}）：条目已在档内、客户端可正常读取，只是工具枚举看不到名字`);
          }
        } catch (error) {
          result.warnings.push(`${group.archiveRel} 登记 (listfile) 出错：${error.message}（条目已注入，不影响客户端读取）`);
        }
      }
      //End By leewheel
      //By leewheel 2026年12月9日 【收尾：只修"表规模虚高"，绝不整档重压】
      // 上一版这里是无条件 repackArchive（整档读完→全部重压→写新档→替换）。致命错误：
      //   它在 patch-WB1(2.00 GB) / patch-WC2(2.08 GB) / patch-WC1(1.34 GB) 上跑，每个档要十几分钟，
      //   主进程被同步的 zlib 占死，界面直接「未响应」——老大实弹卡在「注入客户端补丁档 1341/3164」，
      //   下一条正是 2.00 GB 的 patch-WB1。老大判据：「LadiksMPQEditor 多少文件都没卡死过」，
      //   说得对：Ladik 的 Add File 只往文件尾追加，从不重写整档，只有显式 compact 才碰全文件。
      //
      // 两条前提先纠正（都是我把"看着不对"当成"确实坏了"）：
      //   ① 单块标志（0x81000200）不是坏档证据。真库 SFileReadFile.cpp:746 对单块走独立分支
      //      ReadMpqFileSingleUnit（按 dwCmpSize 整块读），压根不看扇区偏移表。客户端原生档
      //      patch-WB1 的 31 条、patch-ZZN 的 251 条就长这样，真库能正常读出来。
      //      我按"改格式"去改它们 = 把好的改坏：patch-ZZN 实测 45 MB → 108 MB（整体压缩率 0.071，
      //      拆成扇区后反而膨胀）。
      //   ② 真正需要动手的只有一种：block/hash 表**规模虚高**（旧版启动器把 block 表翻倍扩过），
      //      表现为真库数出的文件数虚高、Compact 报 10007(UNKNOWN_FILE_NAMES)。
      //      这种情况**也不用重压内容**：只要重建两张表、把新表追加到文件尾、改 header 就行，
      //      读的量是 99562*16 ≈ 1.6 MB，秒级。→ 走 rebuildTables。
      //
      // 体检本身是只读、只读两张索引表，毫秒级（inspectArchive）。
      // 三种结局：needFull → 重建表；其余 → 一个字都不动，只打印一行结论。
      try {
        const health = mpq.inspectArchive(workTarget);
        //By leewheel 20261210 头部越界也要自愈（不只是“表虚高”才修）。
        // 2026-12-09 14:23 那版写 header 时漏了 HiBlockTablePos64，把 679,821,052 留在只有 66 MB 的
        // patch-ZZN.mpq 里，工具一打开就越界 → “打不开”。而它永远不会自愈：内容全同的那批注入
        // 走 unchangedOnly 短路，连 header 都不重写。rebuildTables 只重建两张索引表、块内容一条不动，
        // 正好把 header 重算成合法值（实测 679,821,052 → block 表末尾）。
        if (health.needFull || health.headerBroken) {
          const rebuilt = mpq.rebuildTables(workTarget);
          if (rebuilt.ok) {
            onLine(`${group.archiveRel} 索引表重建：活条目 ${rebuilt.live}（原 block 表 ${health.blockEntries}、hash 表 ${health.hashEntries} → ${rebuilt.hashEntries}），`
              + (health.headerBroken ? '头部越界已修正、' : '') + `块内容一条没动`);
            result.mpqRepacked = (result.mpqRepacked || 0) + 1;
          } else {
            result.warnings.push(`${group.archiveRel} 索引表重建未完成（${rebuilt.reason}：${rebuilt.message || ''}），条目已在档内、客户端可正常读取`);
          }
        } else {
          // 块格式本来就是真库格式（含客户端原生单块档），保持原样
          onLine(`${group.archiveRel} 块格式已是真库格式（单块 ${health.single} / 多扇区 ${health.multi}），保持原样不重写`);
        }
        //End By leewheel
      } catch (error) {
        result.warnings.push(`${group.archiveRel} 归档体检出错：${error.message}（条目已注入，不影响客户端读取）`);
      }
      //End By leewheel
      //By leewheel 20261206 【服务端 DBC 同步，DBC 唯一落点是 mpq\<档名>\DBFilesClient\】
      // 老大 2026-12-06 定案：更新包不再有 client\data\dbc\ 这个目录，所有 DBC 只放
      //   client\data\mpq\patch-ZZN.mpq\DBFilesClient\<表名>.dbc
      // 启动器每注入一条 DBC 到客户端档之后，必须同时把同一份字节拷进
      //   <Server>\<DataDir>\dbc\<表名>.dbc（平铺，服务端只按 dbc\<表名>.dbc 直读，不递归子目录）。
      // 为什么修这里：以前这条 mpq 通道只注入客户端、从不碰服务端，
      //   而唯一的服务端同步在 applyDbcTree（它只扫 client\data\dbc\），
      //   于是 DBC 全塞在 mpq\ 下的那些包 → 玩家服务端一张新表都拿不到，等于白更新。
      // 判据只看「归档内部路径的第一段是不是 DBFilesClient」+ 后缀 .dbc：
      //   不按目录名、不按档名，因为 enUS\locale-enUS.MPQ 这类档也会带 DBFilesClient。
      const serverDbcDir = path.join(serverRoot, ...String(serverLayout(serverRoot).data || 'ClientData').split('/'), 'dbc');
      for (const item of group.files) {
        const segs = item.arcName.split('\\');
        if (segs.length < 2) continue;
        if (segs[0].toLowerCase() !== 'dbfilesclient') continue;
        const table = segs[segs.length - 1];
        if (!/\.dbc$/i.test(table)) continue;
        const serverTarget = path.join(serverDbcDir, table);
        try {
          await fsp.mkdir(path.dirname(serverTarget), { recursive: true });
          await fsp.copyFile(item.file, serverTarget);
        } catch (error) {
          throw new Error(`DBC ${table} 拷贝到服务端 ${path.relative(serverRoot, serverTarget)} 失败：${error.message}。更新中止`);
        }
        const src = await fsp.stat(item.file);
        const dst = await fsp.stat(serverTarget).catch(() => null);
        if (!dst || dst.size !== src.size)
          throw new Error(`DBC ${table} 服务端副本不完整（源 ${src.size} 字节 ≠ 目标 ${dst ? `${dst.size} 字节` : '缺失'}）。更新中止`);
        onLine(`↳ 服务端同步 ${table} → ${path.relative(serverRoot, serverTarget)}（${dst.size} 字节）`);
        result.dbc.push({ table, archive: path.basename(workTarget), size: src.size, ok: true, file: `${group.archiveRel}/${item.arcName}`, serverPath: serverTarget, serverSize: dst.size });
      }
      //End By leewheel
      //By leewheel 2026年12月9日 老大实弹：执行更新报 `outcome is not defined`，卡在「写入客户端补丁档」。
      // 上次把注入改成分批（每批 80 条）时，只把登记 (listfile) 挪进了上面的循环内（用 addedArcNames），
      // 却把原来这段用 `outcome.results` 的旧代码留在了循环外 —— `outcome` 是块作用域，出了 for 就不存在，
      // 于是整条更新流程在补丁档写完之后抛 ReferenceError，后面的 DBC、数据库、启动器全都没跑。
      // 这段与循环内 2045-2048 完全重复（addedArcNames 就是 created），直接删除，不保留死代码。
    }
  }

  // 3b) 老格式：包里单独的 mpq\*.mpq → 覆盖 Client\Data\
  const mpqFolder = await findDir(folder, ['mpq']);
  if (mpqFolder) {
    const files = (await fsp.readdir(mpqFolder)).filter(name => /\.mpq$/i.test(name));
    for (const name of files) {
      await fsp.copyFile(path.join(mpqFolder, name), path.join(clientRoot, 'Data', name));
      result.mpq++;
      onLine(`补丁档覆盖：Data\\${name}`);
    }
  }

  //By leewheel 20261212 【兜底：补丁档全部写完，再用 StormLib 本体复核一遍档头】
  // 2026-12-12 事故复盘：旧版写档头时漏更新 HiBlockTablePos64，客户端一读就越界，
  // 判"文件损坏"，整个整合包起不来（玩家实弹）。上面每条档注入完都有 JS 侧自检 +
  // rebuildTables，但那是我们自己的判据；这里直接用 StormLib 打开整目录，只有"真打不开"
  // 才动手 —— 而且只改档头那 8 个字节，块内容一条不碰。
  // 判据保守：小于 4GB 的档不可能存在 >4GB 文件，所以真实高位块表无意义，归零一定安全。
  try {
    const doctor = require('./mpq-doctor.cjs');
    const dataDir = clientFrom ? path.join(clientFrom, 'Data') : '';
    if (dataDir && fs.existsSync(dataDir)) {
      const healed = await doctor.healHeaders(dataDir);
      if (healed.length) onLine(`补丁档档头兜底复核：已修正 ${healed.join('、')}`);
      else onLine('补丁档档头兜底复核：全部正常');
    }
  } catch (error) {
    result.warnings.push(`补丁档档头兜底复核没跑起来：${error.message}（不影响已注入的条目）`);
  }
  //End By leewheel

  // 4) DBC 落点守则：唯一合法位置是 client\data\mpq\<档名.mpq>\DBFilesClient\<表名>.dbc
  //By leewheel 20261206 老大 2026-12-06 定案，废除 client\data\dbc\ 这条老通道：
  //  ① DBC 只许放在 client\data\mpq\patch-ZZN.mpq\DBFilesClient\ 下（按档名分目录）；
  //  ② 启动器在 mpq-entries 阶段注入客户端档之后，同一步把同一份字节拷进
  //     <Server>\<DataDir>\dbc\<表名>.dbc（见上面 collectMpqPatchGroups 那段）；
  //  ③ 因此 client\data\dbc\ 这个目录不该再出现，出现了就是包的错，必须让更新失败而不是静默兼容。
  // 为什么删掉老实现：applyDbcTree 只扫 client\data\dbc\，而 DBC 实际都在 mpq\ 下，
  // 这条分支永远空转；留着它只会让下一个维护者以为“有两条通道可以放 DBC”，
  // 又会把同一批表放两处、启动器把服务端旧表盖回去（2026-11-21 那张 3943 条技能表的实弹）。
  // applyDbcTree 函数本身保留（test/dbc-dual-publish.test.cjs 在用它验双发布规则），但安装流程不再调用。
  const legacyDbcDirs = [
    clientFrom ? path.join(clientFrom, 'Data', 'dbc') : '',
    clientFrom ? path.join(clientFrom, 'data', 'dbc') : '',
    path.join(folder, 'dbc'),
    path.join(folder, 'chsspell'),
  ].filter(dir => dir && fs.existsSync(dir));
  if (legacyDbcDirs.length) {
    throw new Error(
      `更新包里出现了已废弃的 DBC 目录：${legacyDbcDirs.map(d => path.relative(folder, d) || d).join('、')}。` +
      'DBC 只能放在 client\\data\\mpq\\patch-ZZN.mpq\\DBFilesClient\\ 下，请重新打包。更新中止',
    );
  }
  //End By leewheel

  // 5) SQL：server\SQL\<库名>\*.sql
  //By leewheel 2026年11月7日 数据库脚本必须全部导入成功；任何失败/库不存在/连不上都让整次更新失败。
  // 旧实现把失败转成“待办 + 警告”，还照样写“更新成功”，结果服务端起不来（老大 2026-11-07 明确要求改掉）。
  const sqlRoot = (serverFrom ? await findDir(serverFrom, ['SQL']) : '') || (await findDir(folder, ['SQL']));
  if (sqlRoot) result.sqlRoot = sqlRoot;
  if (importSqlFiles && sqlRoot) {
    onPhase('sql');
    try {
      result.sql = await importSqlTree(serverRoot, sqlRoot, { onLine, warnings: result.warnings, conns, waitMs, onPlan: onSqlPlan, onFileStart: onSqlFileStart, onFileDone: onSqlFileDone });
      onLine(`SQL：已导入 ${result.sql.length} 个脚本`);
    } catch (error) {
      result.sqlError = String(error?.message || error);
      throw error;
    }
  }

  //By leewheel 2026年11月9日 数据表核对（老大要求）：SQL 导完立刻按包里的 dbcheck 清单核一遍。
  // 清单是打包时从 3395 导出的“每个库有哪些表、每张表有哪些字段”，这里只读、只比、不改库。
  // 缺表/缺字段分两种处理：本包 SQL 声明要建的 → 抛错中止（脚本没生效）；本来不归本包管的 → 记警告 + 写明细。
  // 注意：调用方明确说了“不要导 SQL”时（importSqlFiles=false）也跳过核对 ——
  // 没导库却按清单核对，只会把“我们故意没导”判成“脚本没生效”，把更新拦下来。
  if (importSqlFiles) {
    const manifest = await require('./db-schema.cjs').readManifest(folder).catch(() => null);
    if (manifest) {
      onPhase('dbcheck');
      const dbSchema = require('./db-schema.cjs');
      const report = await dbSchema.checkSchema({
        query: (sql, database) => mysqlQuery(serverRoot, sql, connForDatabase(conns, database)),
        manifest,
        sqlRoot: result.sqlRoot || '',
        onLine,
      }).catch(error => ({ databases: 0, tables: 0, columns: 0, problems: [], warnings: [`数据表核对没跑起来：${error.message}`], details: [], missingTables: 0, missingColumns: 0, failed: true }));
      result.dbcheck = {
        databases: report.databases, tables: report.tables, columns: report.columns,
        missingTables: report.missingTables, missingColumns: report.missingColumns,
        problems: report.problems, warnings: report.warnings, manifest: manifest.name,
      };
      // 报告落盘：界面只说摘要，具体缺哪张表哪个字段写文件，方便老大直接拿去对账
      try {
        const at = new Date().toISOString();
        const dir = path.join(root, '.coa-launcher', 'dbcheck');
        await fsp.mkdir(path.join(dir, '..'), { recursive: true });
        await fsp.mkdir(dir, { recursive: true });
        const stamp = at.replace(/[:.]/g, '-').slice(0, 19);
        await fsp.writeFile(path.join(dir, `dbcheck-${stamp}.md`), dbSchema.renderReport({ manifest, result: report, at }), 'utf8');
        await fsp.writeFile(path.join(dir, `dbcheck-${stamp}.json`), JSON.stringify({ at, manifest: manifest.name, source: manifest.data.source || '', ...report }, null, 2), 'utf8');
        result.dbcheck.report = path.join(dir, `dbcheck-${stamp}.md`);
        onLine(`数据表核对报告：${path.join('.coa-launcher', 'dbcheck', `dbcheck-${stamp}.md`)}`);
      } catch (error) {
        result.warnings.push(`数据表核对报告没写成：${error.message}`);
      }
      if (report.problems.length) {
        const list = report.problems.slice(0, 4).join('；');
        throw new Error(`数据表核对没通过（缺少 ${report.problems.length} 项，本包 SQL 该建的表/字段没生效）：${list}${report.problems.length > 4 ? ' …' : ''}。详见 .coa-launcher\\dbcheck 下的报告。更新中止`);
      }
      if (report.missingTables || report.missingColumns) {
        result.warnings.push(`数据表核对：目标库比清单少 ${report.missingTables} 张表、${report.missingColumns} 个字段（不是本包负责创建的，只做提示，详见 .coa-launcher\\dbcheck）`);
      }
    }
  }

  //By leewheel 2026年11月6日 启动器自己也能随包更新：
  // 🔴 正在运行的 exe 不能改名也不能覆盖（运行镜像不共享删除权限），会报
  //    EBUSY: resource busy or locked, copyfile ... -> CoA启动器.exe（老大实测）。
  // 所以这里只把新 exe 落成 CoA启动器.new.exe，替换由 Update.exe 在旧进程退出后完成。包删不删都不影响。
  const launcherFrom = await findDir(folder, ['launcher']);
  if (launcherFrom) {
    onPhase('launcher');
    const names = await fsp.readdir(launcherFrom).catch(() => []);
    const exeName = names.find(name => /^CoA启动器\.exe$/i.test(name)) || names.find(name => /\.exe$/i.test(name));
    if (exeName) {
      const staged = path.join(root, 'CoA启动器.new.exe');
      await fsp.copyFile(path.join(launcherFrom, exeName), staged);
      //By leewheel 2026年11月15日 独立更新器落到 <root>\LauncherUpdate\Update.exe：替换的唯一入口。
      // ⚠️ 不放 Update\：那是更新包临时目录，装完会被整体清掉（实弹：更新后 Update\Update.exe 消失）。
      // 包里没带也不致命——启动器每次启动会从自己的 resources 里补一份。
      const updaterSource = names.find(name => /^Update\.exe$/i.test(name));
      if (updaterSource) {
        await fsp.mkdir(path.join(root, 'LauncherUpdate'), { recursive: true }).catch(() => {});
        await fsp.copyFile(path.join(launcherFrom, updaterSource), path.join(root, 'LauncherUpdate', 'Update.exe')).catch(() => {});
      }
      result.launcherPending = true;
      onLine('启动器新版本已就位：关闭启动器后自动替换');
    } else {
      result.warnings.push('包里有 launcher 目录但没找到 exe，启动器未更新');
    }
  }

  //By leewheel 2026年11月6日 配置只按**新参数**写：包里的 configs\configs.patch.json 逐键应用，
  // 不再整份覆盖玩家的 .conf（老大要求；否则玩家自己改的设置每次更新都会被冲掉）。
  const patchFile = path.join(folder, 'configs', 'configs.patch.json');
  if (fs.existsSync(patchFile)) {
    //By leewheel 2026年11月8日 这是收尾的“逐键写参数”，不是前面的整份覆盖配置。
    // 以前借用 'configs'，界面会把已经走完的步骤倒退回“覆盖配置”，看着像卡住了。
    onPhase('config-patch');
    try {
      const patchResult = await require('./config-patch.cjs').applyConfigPatch(path.join(root, 'Server'), patchFile);
      const keys = patchResult.applied.reduce((sum, item) => sum + item.keys.length, 0);
      result.configPatch = { files: patchResult.applied.length, keys };
      onLine(keys ? `配置：已写入 ${keys} 个新参数（只改动值，其他行原样保留）` : '配置：没有需要更新的参数');
    } catch (error) {
      //By leewheel 2026年11月7日 配置参数没写进去，服务端可能因缺参数起不来，必须中止而不是只记警告。
      throw new Error(`配置参数写入失败：${error.message}。更新中止`);
    }
  }

  if (snapshot.saved) { result.backup = snapshotDir; onLine(`被覆盖的 ${snapshot.saved} 个文件已留底：${path.relative(root, snapshotDir)}`); }

  //By leewheel 2026年11月8日 最后一道门：文件是不是真的换成包里的了。
  // 放在 configs.patch.json 之后、return 之前，覆盖所有归位动作（服务端/配置/客户端/Runtime/CoA-Bots/mpq）。
  // 对不上就抛错 → 不记版本、界面报失败，绝不写“更新成功”。
  if (serverFrom || clientFrom || configsFrom) {
    onPhase('verify');
    result.verify = await verifyInstalled({ folder, root, serverRoot, clientRoot });
    onLine(`核对：${result.verify.checked} 个文件已按包内容落地`);
    if (result.verify.problems.length) {
      const list = result.verify.problems.slice(0, 5).join('；');
      throw new Error(`文件落地核对没通过（共 ${result.verify.problems.length} 处）：${list}${result.verify.problems.length > 5 ? ' …' : ''}。更新中止`);
    }
  }
  //By leewheel 2026年11月30日 插件替换成功（核对也过了）才清备份；中途失败则留下 .coa-removed-addons 供手动恢复
  await dropAddonBin(clientRoot, onLine);
  return result;
}

module.exports = {
  API, HISTORY, LAST, SNAPSHOT, DEFAULT_MIRRORS, mirrorCandidates, parseVersion, compareVersions, releaseIsNewer, versionOf, normalizeVersion,
  listReleases, pickAsset, assetKeyFromAsset, pendingReleases, baselineCovered, queueUpTo, installedVersion, readHistory, recordVersion, recordBaselineVersions, dateOf,
  //By leewheel 2026年11月10日 累积包（只下最后一个）与 SQL 数字排序，单测直接打这两个
  naturalCompare, coverageOf, coverageMap,
  download, downloadOnce, extractZip, contentRoot, copyTree, clientMpqs, readDbcMap, injectDbc, injectIntoArchive,
  //By leewheel 2026年11月9日 落地后验 zip 签名（单测用）
  looksLikeZip,
  //By leewheel 2026年11月8日 装完自检（队列收尾的主进程侧也要用 fileMd5 核世界服 exe）
  verifyInstalled, fileMd5,
  //By leewheel 2026年11月6日 镜像测速：给“下载优先走最快的源”用
  probeMirror, rankMirrors, mirrorsFromRanking, parseReleaseUrl, describeProbeFailure,
  applyDbcTree, mysqlPaths, readDbConfig, readMysqlIni, readAdminClient, mysqlQuery, waitForMysql, importSqlFile, importSqlTree, importSql, applyUpdate, findDir, walkFiles,
};
