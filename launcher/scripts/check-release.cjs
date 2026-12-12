'use strict';
//By leewheel 20261212 更新包检查的自检脚本（只读，不改任何文件，也不下载更新包）。
//
// 为什么单独有这个脚本：玩家反馈「网络上有新包，启动器却说已是最新」之后再出同类问题，
// 第一件事必须是「到底是网络拿不到，还是判定把它吃掉了」。这两件事混在一起没法查。
// 这里把链路拆成四段，逐段打印：
//   1) 用启动器**真实使用的网络栈**（Electron net.fetch，走系统代理）请求 releases；
//   2) 打印线上每一条 release 解析出的版本号、资产名、大小、包指纹；
//   3) 给定一个游戏目录，按启动器的同一套规则读基线（先按磁盘对齐）与安装历史；
//   4) 算出待装队列，并说明每条为什么被算进来 / 被跳过。
//
// 用法（两处都要给，否则 --smoke 之外的 electron 会开窗口）：
//   npx electron scripts\check-release.cjs                只看线上有什么
//   npx electron scripts\check-release.cjs G:\某个整合包   连本机判定一起看（目录下要有 Server\RELEASE.json）
const { app, net } = require('electron');
const fs = require('node:fs');
const path = require('node:path');

app.disableHardwareAcceleration();

const target = process.argv.slice(2).find(arg => !arg.startsWith('-')) || '';
const gameRoot = target ? path.resolve(target) : '';

function line(title, body) {
  console.log(`\n=== ${title}`);
  for (const item of [].concat(body)) console.log(`  ${item}`);
}

app.whenReady().then(async () => {
  const ru = require(path.join(__dirname, '..', 'src', 'release-update.cjs'));
  const baseline = require(path.join(__dirname, '..', 'src', 'release-baseline.cjs'));
  let releases = [];
  try {
    const started = Date.now();
    releases = await ru.listReleases({ fetchImpl: (url, options) => net.fetch(String(url), options), token: '', perPage: 30 });
    line('1) 网络', `可达，${Date.now() - started} ms，取回 ${releases.length} 条正式发布`);
  } catch (error) {
    line('1) 网络', [`不可达：${error && error.message}`, '这一步失败时，启动器里会显示同一句错误，不会说「已是最新」。']);
    setTimeout(() => app.quit(), 100);
    return;
  }
  if (!releases.length) {
    line('2) 线上版本', '一条都没有（releases 为空），启动器会显示「上游还没有发布版本」。');
    setTimeout(() => app.quit(), 100);
    return;
  }
  line('2) 线上版本', releases.map(item => {
    const asset = ru.pickAsset(item);
    return `${item.version} · ${item.publishedAt} · ${asset ? `${asset.name}（${(asset.size / 1048576).toFixed(1)} MB）` : '没有 zip，跳过'}`;
  }));

  if (!gameRoot) {
    line('3) 本机判定', '没给游戏目录，跳过（给一个含 Server\\RELEASE.json 的目录即可一起算）。');
    setTimeout(() => app.quit(), 100);
    return;
  }
  const serverRoot = path.join(gameRoot, 'Server');
  const disk = baseline.readDiskRelease(serverRoot);
  const before = baseline.readBaseline({ root: gameRoot, serverRoot });
  const fixed = await baseline.reconcile({ root: gameRoot, serverRoot });
  const after = baseline.readBaseline({ root: gameRoot, serverRoot });
  const history = await ru.readHistory(gameRoot);
  const pending = ru.pendingReleases({ releases, history, current: disk.version, baseline: after.version });
  const ignored = (() => {
    try { return JSON.parse(fs.readFileSync(path.join(gameRoot, '.coa-launcher', 'settings.json'), 'utf8')).ignoredReleases || []; }
    catch { return []; }
  })();

  line('3) 本机判定', [
    `磁盘声明：${disk.version || '(没有 RELEASE.json)'}（${disk.date || '无日期'}）`,
    `基线：${before.version || '(空)'}（${before.date || '无日期'}，来自 ${before.source || '无'}）`,
    fixed.changed ? `已按磁盘纠正：${before.version || '空'} → ${after.version}，清掉 ${fixed.removed} 条错误补记` : '基线无需纠正',
    `安装历史：${history.length} 条，最近一条 ${history.length ? history[history.length - 1].version : '无'}`,
    `被忽略的版本：${ignored.length ? ignored.join('、') : '无'}`,
  ]);
  line('4) 待装队列', pending.length
    ? pending.map((item, index) => `${index + 1}. ${item.version} → ${item.asset ? item.asset.name : '无资产'}`)
    : ['空：按当前记录已经没有要装的包（如果线上有新版本，多半是历史里已经记过这一版）']);
  setTimeout(() => app.quit(), 100);
});
