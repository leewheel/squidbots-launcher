'use strict';
// t(key, englishText, vars) - English lives in the code, other languages in locales/<lang>.json.
// Adding a language = adding one JSON file with the keys you want to translate.
const I18N = { lang: 'en', dict: {} };

async function loadLocale(lang) {
  I18N.lang = lang;
  I18N.dict = {};
  document.documentElement.lang = lang === 'zh' ? 'zh-CN' : lang;
  if (lang === 'en') return;
  try {
    const response = await fetch(`locales/${lang}.json`);
    if (response.ok) I18N.dict = await response.json();
  } catch {}
}

function t(key, fallback, vars) {
  let text = Object.hasOwn(I18N.dict, key) ? I18N.dict[key] : fallback;
  if (vars) text = text.replace(/\{(\w+)\}/g, (_m, name) => (vars[name] ?? `{${name}}`));
  return text;
}

// Errors come in English from the realm service and the launcher engine; a locale translates
// them with "err:<English message>" keys, anything unknown is shown as is.
//By leewheel 2026-11-02 中文发射版：支持带变量的报错文案模板（err:Port {port} is already used…）
//模板键里用 {name} 占位，译文里同样用 {name} 取同一个值，顺序可以与原文不同。
let errCache = { lang: '', list: [] };
function errTemplates() {
  if (errCache.lang === I18N.lang) return errCache.list;
  const list = [];
  for (const [key, text] of Object.entries(I18N.dict)) {
    if (!key.startsWith('err:') || !key.includes('{')) continue;
    const names = [];
    const parts = key.slice(4).split(/\{(\w+)\}/g);
    // split 的偶数位是字面量、奇数位是占位名
    //By leewheel 20261201 占位改成 (.*?)：很多英文原文里的可变部分是"有就带上、没有就空"
    // （例如 "…used by another program (C:\x.exe). Stop it" 与不带括号的形态），(.+?) 匹配不了空串，
    // 那些句子就永远翻不出来。改成 (.*?) 后两种形态都能命中，已有的 53 条模板行为不变。
    const source = parts.map((part, index) => (index % 2 ? (names.push(part), '(.*?)') : part.replace(/[.*+?^${}()|[\]\\]/g, '\\$&'))).join('');
    try { list.push({ names, text, pattern: new RegExp(`^${source}$`) }); } catch { /* 不合法的模板直接忽略 */ }
  }
  errCache = { lang: I18N.lang, list };
  return list;
}
//By leewheel 20261201 玩家看到的报错不许是裸的英文错误码（老大要求：所有玩家可见内容必须是中文）。
// 语言包里 280 条 err: 只覆盖我们自己写的话；系统层抛出来的东西（spawn EPERM、ENOENT、ECONNREFUSED、
// ETIMEDOUT…）从来没人翻，直接弹在界面上玩家根本看不懂。
// 这里做最后一道兜底：中文界面下，只要整句话里没有汉字、又带着 E 开头的系统错误码，就翻成中文说明，
// 并把错误码与"提交 BUG"的指引留在里面，方便老大反查。英/法/俄界面一律不动。
const ERR_PLAIN = {
  EPERM: '操作被系统拒绝（EPERM），多半是杀毒软件或系统的权限策略拦住了启动器',
  EACCES: '没有权限访问这个文件或文件夹（EACCES）',
  ENOENT: '找不到需要的程序或文件（ENOENT）',
  ECONNREFUSED: '连不上服务（ECONNREFUSED），数据库或服务器可能还没启动',
  ECONNRESET: '连接被对面断开了（ECONNRESET）',
  ETIMEDOUT: '连接超时（ETIMEDOUT）',
  ESOCKETTIMEDOUT: '连接超时（ESOCKETTIMEDOUT）',
  ENOTFOUND: '域名解析失败（ENOTFOUND），请检查网络',
  EAI_AGAIN: '域名解析暂时失败（EAI_AGAIN），请检查网络',
  ENOSPC: '磁盘空间不足（ENOSPC）',
  EBUSY: '文件正被别的程序占用（EBUSY）',
  EPIPE: '连接已断开（EPIPE）',
  EMFILE: '同时打开的文件太多（EMFILE）',
  EADDRINUSE: '端口已被别的程序占用（EADDRINUSE）',
  EROFS: '这个位置是只读的（EROFS）',
  EISDIR: '这里要的是文件，给的却是文件夹（EISDIR）',
  ENOTDIR: '这里要的是文件夹，给的却是文件（ENOTDIR）',
  EEXIST: '同名文件或文件夹已经存在（EEXIST）',
};
function systemErrorText(message) {
  const text = String(message ?? '');
  if (I18N.lang !== 'zh' || !text) return text;
  // 已经有汉字（我们自己写好的中文）就别碰
  if (/[\u4e00-\u9fa5]/.test(text)) return text;
  const code = (/\b(E[A-Z]{2,12})\b/.exec(text) || [])[1];
  if (!code) return text;
  const plain = ERR_PLAIN[code];
  const starting = /^\s*spawn\b/i.test(text) ? '启动外部程序失败' : '';
  if (!plain) return `程序出错（${code}）。请把这条信息和日志一起提交 BUG。`;
  return `${starting ? `${starting}：` : ''}${plain}。请把这条信息和日志一起提交 BUG。`;
}
//End By leewheel

function translateError(message) {
  const key = `err:${message}`;
  if (Object.hasOwn(I18N.dict, key)) return I18N.dict[key];
  const text = String(message ?? '');
  if (!text) return text;
  for (const template of errTemplates()) {
    const found = template.pattern.exec(text);
    if (!found) continue;
    const values = Object.fromEntries(template.names.map((name, index) => [name, found[index + 1]]));
    return template.text.replace(/\{(\w+)\}/g, (_m, name) => (values[name] ?? `{${name}}`));
  }
  //By leewheel 20261201 语言包没覆盖的，最后过一遍系统错误码兜底（中文界面才生效）
  return systemErrorText(text);
}

function formatNumber(value) { return Number.isFinite(Number(value)) ? new Intl.NumberFormat(I18N.lang).format(Number(value)) : '—'; }
function formatBytes(value) {
  if (!Number.isFinite(value)) return '—';
  // French says octets (o, Ko, Mo…), Russian байты (Б, КБ, МБ…).
  const units = { fr: ['o', 'Ko', 'Mo', 'Go', 'To'], ru: ['Б', 'КБ', 'МБ', 'ГБ', 'ТБ'] }[I18N.lang] || ['B', 'KB', 'MB', 'GB', 'TB'];
  let i = 0;
  while (value >= 1024 && i < units.length - 1) { value /= 1024; i++; }
  return `${new Intl.NumberFormat(I18N.lang, { maximumFractionDigits: i >= 2 ? 1 : 0, minimumFractionDigits: i >= 2 ? 1 : 0 }).format(value)} ${units[i]}`;
}
function formatDate(value, withTime = false) {
  const date = new Date(value);
  if (!value || Number.isNaN(date.getTime())) return '—';
  return new Intl.DateTimeFormat(I18N.lang, withTime ? { dateStyle: 'medium', timeStyle: 'short' } : { dateStyle: 'medium' }).format(date);
}
function formatDuration(seconds) {
  if (!Number.isFinite(seconds) || seconds <= 0) return '—';
  const h = Math.floor(seconds / 3600);
  const m = Math.floor((seconds % 3600) / 60);
  if (h >= 24) return t('time.days', '{d} d {h} h', { d: Math.floor(h / 24), h: h % 24 });
  if (h) return t('time.hours', '{h} h {m} min', { h, m });
  if (m) return t('time.minutes', '{m} min', { m });
  return t('time.seconds', '{s} s', { s: Math.max(1, Math.round(seconds)) });
}
// Short form for small tiles: "1 h 17", "3 d 4 h", "42 min".
function formatCompactDuration(seconds) {
  if (!Number.isFinite(seconds) || seconds <= 0) return '—';
  const h = Math.floor(seconds / 3600);
  const m = Math.floor((seconds % 3600) / 60);
  if (h >= 24) return t('time.compactDays', '{d} d {h} h', { d: Math.floor(h / 24), h: h % 24 });
  if (h) return t('time.compactHours', '{h} h {m}', { h, m: String(m).padStart(2, '0') });
  return t('time.minutes', '{m} min', { m: Math.max(1, m) });
}
function timeAgo(value) {
  const seconds = (Date.now() - new Date(value).getTime()) / 1000;
  return Number.isFinite(seconds) ? formatDuration(seconds) : '—';
}
