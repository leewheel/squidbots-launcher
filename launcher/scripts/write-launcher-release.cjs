//By leewheel 2026年11月9日 打包后生成「启动器发版清单」launcher-release.json。
// 为什么要有这个东西：启动器自更新要一条**最轻最稳**的通道。GitHub API 在国内经常连不上、还会限流；
// 而 jsDelivr（国内有节点）能直接读仓库里的纯文本文件，几十字节，秒开。
// 所以发版流程固定为：
//   1) npm run dist:obf → 产出 dist\CoA-Launcher-<版本号>.exe，本脚本自动写 launcher-release.json；
//   2) 把 launcher-release.json 提交到 main（jsDelivr 立刻能读到）；
//   3) 在 GitHub 建 Release：title = COA-LAUNCHER-<版本号>，资产只放那个 exe。
// 数据全部实测得来（sha256 现算、size 现读），不靠人手填，避免发出去的清单和 exe 对不上。
//By leewheel 2026年11月18日 老大定案只保留一个版本（带打赏、首屏收款码），11-17 短暂做过的双渠道机制已删除，
// 这里回到单一清单 / 单一标题前缀。
const fs = require('node:fs');
const path = require('node:path');
const crypto = require('node:crypto');

const launcherDir = path.resolve(__dirname, '..');
const repoRoot = path.resolve(launcherDir, '..');
const pkg = JSON.parse(fs.readFileSync(path.join(launcherDir, 'package.json'), 'utf8'));
const version = String(pkg.version || '');
if (!/^\d+\.\d+\.\d+$/.test(version)) {
  console.error(`版本号不合法：${version}（应为 1.0.yyyymmddHHMM）`);
  process.exit(1);
}

const exeName = `CoA-Launcher-${version}.exe`;
const exePath = path.join(launcherDir, 'dist', exeName);
if (!fs.existsSync(exePath)) {
  console.error(`找不到安装包：${exePath}\n请先运行 npm run dist:obf`);
  process.exit(1);
}

const stat = fs.statSync(exePath);
// 375MB 的包不能一次性 readFileSync 再逐字节遍历（3.75 亿次迭代，要跑十几分钟）：分块读、块级喂 hash
const hash = crypto.createHash('sha256');
{
  const fd = fs.openSync(exePath, 'r');
  const buffer = Buffer.alloc(4 * 1024 * 1024);
  try {
    for (;;) {
      const read = fs.readSync(fd, buffer, 0, buffer.length, null);
      if (read <= 0) break;
      hash.update(buffer.subarray(0, read));
    }
  } finally { fs.closeSync(fd); }
}
const sha256 = hash.digest('hex');

//By leewheel 2026年11月19日 发布门禁：这份 exe 必须先有「能启动、能画出首页」的证明（prove-launcher.cjs 写的
// <exe>.proof.json，里面记着 sha256）。没有证明、或证明不是这份 exe 的，一律拒绝写清单 —— 免得又出现
// “exe 换了、跑的还是老代码 / 根本起不来”这种发出去才发现的事故。
{
  const proofFile = `${exePath}.proof.json`;
  if (!fs.existsSync(proofFile)) {
    console.error(`拒绝生成清单：${exeName} 没有发布证明。\n请先跑 node scripts\\prove-launcher.cjs（dist:obf 会自动跑）。`);
    process.exit(1);
  }
  let proof = null;
  try { proof = JSON.parse(fs.readFileSync(proofFile, 'utf8')); } catch { /* 坏文件按没有处理 */ }
  if (!proof?.sha256) {
    console.error(`拒绝生成清单：${path.basename(proofFile)} 读不出来（不是有效 JSON）。`);
    process.exit(1);
  }
  if (proof.sha256 !== sha256) {
    console.error(`拒绝生成清单：发布证明对应的是另一份 exe（证明 ${String(proof.sha256).slice(0, 16)}… ≠ 当前 ${sha256.slice(0, 16)}…）。\n请重新跑 node scripts\\prove-launcher.cjs。`);
    process.exit(1);
  }
}

// 发版说明：命令行 --notes "…" 优先，其次读 dist\release-notes.txt，最后用一句占位
//By leewheel 2026年12月2日 说明只写玩家能感知的「修了什么、加了什么」（老大 2026-12-02 原话：
// 「我们只要玩家知道启动器修复了什么 bug，增加了什么功能，而不是你这些屁话」）。
// 原来这里写的是「点哪几下」的操作手册（本地绝对路径、jsDelivr 通道、建 Release 的步骤），
// 那份东西被当成 Release 正文发给玩家看过一次，当场被批。现在拆成两个文件：
//   发版说明_<版本>.md  → 玩家向，就是 Release 正文，末尾自动补 sha256 校验行
//   发版操作_<版本>.md  → 只给发版人看的操作步骤，不发出去
const notesArgIndex = process.argv.indexOf('--notes');
const notesFile = path.join(launcherDir, 'dist', 'release-notes.txt');
const notes = notesArgIndex > 0
  ? String(process.argv[notesArgIndex + 1] || '')
  : (fs.existsSync(notesFile) ? fs.readFileSync(notesFile, 'utf8').trim() : `启动器 ${version}`);

const manifest = {
  version,
  title: `COA-LAUNCHER-${version}`,
  asset: exeName,
  size: stat.size,
  sha256,
  notes,
  at: new Date().toISOString(),
};

// 两处都写：dist\ 里留一份给发版人看，仓库根写一份给 jsDelivr 读（git add 时带上）
for (const target of [path.join(launcherDir, 'dist', 'launcher-release.json'), path.join(repoRoot, 'launcher-release.json')]) {
  fs.writeFileSync(target, `${JSON.stringify(manifest, null, 2)}\n`, 'utf8');
}

// 发版操作：把「点哪几下」写清楚，省得每次想。**只给发版人看，不进 Release**。
const guide = `# COA 启动器 ${version} 发版操作

## 1. 文件
- 安装包：${exePath}
- 大小：${stat.size} 字节（${(stat.size / 1048576).toFixed(1)} MB）
- sha256：${sha256}

## 2. 提交清单（jsDelivr 通道）
把 \`${path.join(repoRoot, 'launcher-release.json')}\` 提交到 main 分支。
启动器启动时会先读 https://cdn.jsdelivr.net/gh/leewheel/squidbots-launcher@main/launcher-release.json

## 3. 建 GitHub Release
- Release title：COA-LAUNCHER-${version}　Tag：**COA-LAUNCHER-${version}**
  （tag 必须带 COA-LAUNCHER- 前缀，与 title 完全一致。只写版本号会让启动器按
  /releases/download/${version}/ 下载时全部 404，9 个镜像白扔 8 个，只剩 latest 兜底能通）
- 资产：只上传 \`${exeName}\`
- **正文用 dist\\发版说明_${version}.md 的内容**（玩家向；末尾那行 sha256 是启动器二次校验用的，别删）

## 4. 验证
老版本启动器打开 → 启动约 1.5 秒后自动检查 → 自动下载 → 横幅显示「X 秒后自动重启安装」→
**自己重启换成新版**（不停服务端进程）。老版本在换上去之前装不了更新包，这是有意的。

## 5. 收尾
先确认上传成功、核对 API digest 与本地 sha256 一致，再删旧 Release 与 tag。
`;
fs.writeFileSync(path.join(launcherDir, 'dist', `发版操作_${version}.md`), guide, 'utf8');

// 发版说明 = Release 正文 = 玩家向。末尾必须留 sha256 行：启动器拿它做二次校验
// （launcher-selfupdate.cjs 的 sha256FromBody 认 `<资产名> sha256=<hex>` 这种写法）。
fs.writeFileSync(path.join(launcherDir, 'dist', `发版说明_${version}.md`),
  `${notes}\n\n${exeName} sha256=${sha256}\n`, 'utf8');

console.log(`发版清单已生成：`);
console.log(`  版本   ${version}`);
console.log(`  资产   ${exeName}`);
console.log(`  大小   ${stat.size} 字节`);
console.log(`  sha256 ${sha256}`);
console.log(`  写入   dist\\launcher-release.json`);
console.log(`  写入   ${path.join(repoRoot, 'launcher-release.json')}（发版时提交到 main）`);
