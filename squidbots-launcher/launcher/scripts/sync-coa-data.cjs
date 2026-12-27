//By leewheel 2026年12月2日 COA 数据信息站同步脚本
// 老大要求把群友做的 COA 资料站集成进启动器首页「COA 数据信息」卡片。
// 站点有 8000 多个文件、三百多 MB，不能进 git（仓库会被撑爆），所以：
//   源码永远留在 OtherProject/mycoa-website，构建前用本脚本整树同步到 launcher/coa-data，
//   再由 electron-builder 的 extraResources 原样打进安装包（不进 asar，静态资源才能被直接读取）。
// 目标目录已在 .gitignore 里忽略，谁 clone 下来都要先跑一次同步。
// 同步规则（增量、可重复跑）：
//   1. 源里有、目标没有 → 拷；
//   2. 源文件比目标新或大小不同 → 覆盖；
//   3. 目标有、源里没有 → 删（换掉的文件、清掉的黑猫助手素材不会残留进包）。
const fs = require('node:fs');
const path = require('node:path');

const root = path.resolve(__dirname, '..');
// 允许用环境变量指向别处的站点源码（换机器构建时不用改代码）
const source = path.resolve(process.env.COA_DATA_SOURCE || path.join(root, '..', '..', '..', 'OtherProject', 'mycoa-website'));
const target = path.join(root, 'coa-data');

// 站点源码根目录下这几样不进包：版本库、托管说明用的截图、依赖目录
const SKIP = new Set(['.git', 'docs', 'node_modules', '.github', '.gitignore']);

function fail(message) {
  console.error(`[coa-data] ${message}`);
  process.exit(1);
}

if (!fs.existsSync(path.join(source, 'index.html'))) fail(`找不到站点源码：${source}\n  请确认 OtherProject/mycoa-website 存在，或用 COA_DATA_SOURCE 指定路径。`);

const started = Date.now();
fs.mkdirSync(target, { recursive: true });

let copied = 0;
let kept = 0;
let bytes = 0;
const wanted = new Set();

function sync(from, to, relative) {
  for (const item of fs.readdirSync(from, { withFileTypes: true })) {
    if (!relative && SKIP.has(item.name)) continue;
    const src = path.join(from, item.name);
    const dst = path.join(to, item.name);
    const rel = relative ? `${relative}/${item.name}` : item.name;
    if (item.isDirectory()) {
      fs.mkdirSync(dst, { recursive: true });
      sync(src, dst, rel);
      continue;
    }
    wanted.add(rel.replace(/\\/g, '/'));
    const size = fs.statSync(src).size;
    bytes += size;
    // 目标文件比源新且大小一致：视为已同步，跳过（增量重跑几乎是秒级）
    const old = fs.existsSync(dst) ? fs.statSync(dst) : null;
    if (old && old.size === size && old.mtimeMs >= fs.statSync(src).mtimeMs) { kept += 1; continue; }
    fs.copyFileSync(src, dst);
    copied += 1;
  }
}
sync(source, target, '');

// 清掉源里已经没有的文件（逐个小量删除，不做整目录递归删除）
let removed = 0;
function prune(dir, relative) {
  for (const item of fs.readdirSync(dir, { withFileTypes: true })) {
    const full = path.join(dir, item.name);
    const rel = (relative ? `${relative}/${item.name}` : item.name).replace(/\\/g, '/');
    if (item.isDirectory()) { prune(full, rel); if (!fs.readdirSync(full).length) fs.rmdirSync(full); continue; }
    if (!wanted.has(rel)) { fs.unlinkSync(full); removed += 1; }
  }
}
prune(target, '');

// 自检：入口文件必须在，否则启动器打开时是白屏
if (!fs.existsSync(path.join(target, 'index.html'))) fail('同步完成但缺少 index.html，站点结构不对。');
if (!fs.existsSync(path.join(target, 'assets', 'portal.js'))) fail('同步完成但缺少 assets/portal.js，站点结构不对。');

console.log(`[coa-data] 已同步到 ${target}：拷入 ${copied}、跳过 ${kept}、清理 ${removed}，共 ${wanted.size} 个文件 / ${(bytes / 1048576).toFixed(1)} MB（${((Date.now() - started) / 1000).toFixed(1)} 秒）`);
