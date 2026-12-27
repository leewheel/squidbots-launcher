'use strict';
// Settings of a local repack (.conf files), edited in place.
//
// A value is changed on its own line and nothing else moves: comments, order, spacing and line
// endings stay as they were. Every write keeps a copy of the file first, and every change made
// here is recorded so an upgrade can carry it to the next version of the repack.
//
// Where the files are (Jealous-Sound repack, optionally with CoA Bots next to it):
//   Settings/<name>.conf.template   worldserver, authserver and coa.conf are generated from these at
//                                   every start, so the template is what gets edited;
//   Core/configs/modules/*.conf     module settings;
//   CoA-Bots/Core/configs/modules/  the bot server's own module settings (playerbots.conf...).
// Values that hold database passwords are never sent to the page and cannot be edited here.
const fs = require('node:fs');
const fsp = require('node:fs/promises');
const path = require('node:path');
const { atomicJson, readJson } = require('./release-format.cjs');
//By leewheel 20261201 设置目录改走 catalog.cjs：server-settings.json 的精选设置 + 鲜活世界的 254 项选项
// 合并成同一份目录，界面不用改代码就多出「鲜活世界」一区（上游 0.5.x 的同一套实现）。
const CATALOG = require('./catalog.cjs');
//By leewheel 2026-11-02 布局适配：设置文件的位置（官方整合包 Core/configs、发布版 configs）
const { serverLayout } = require('./layout.cjs');

const KEY = /^[A-Za-z][A-Za-z0-9_.-]{0,99}$/;
const LINE = /^([ \t]*)([A-Za-z][A-Za-z0-9_.-]*)([ \t]*=[ \t]*)([^\r\n]*?)([ \t]*)$/;
const SECRET = /(DatabaseInfo|Password|Secret|Token|ApiKey)$/i;
const TEMPLATED = new Set(['worldserver.conf', 'authserver.conf', 'coa.conf']);
const GENERATED = new Set(['coa_bugreport.conf']);
const MAX_FILE = 4 * 1024 * 1024;
const BACKUPS = '.coa-launcher/config-backups';
const CHANGES = '.coa-launcher/config-changes.json';

// 20260929-103512-123: sortable, and two saves in the same second never share a folder.
let lastStamp = '';
function stamp() {
  let value = new Date().toISOString().replace(/[-:]/g, '').replace('T', '-').replace(/\.(\d{3})Z$/, '-$1');
  if (value <= lastStamp) value = lastStamp.replace(/(\d{3})$/, n => String(Number(n) + 1).padStart(3, '0'));
  lastStamp = value;
  return value;
}
const STAMP = /^\d{8}-\d{6}-\d{3}$/;

//By leewheel 2026-11-03 全角数字/标点归一化：中文输入法下 "１．２６"、"－１"、"１，２" 都能当正常值保存
//By leewheel 20261120 追加全角冒号："０５：３０" 也要能存成 05:30（天气时段起点用）
function normalizeNumber(value) {
  return String(value ?? '')
    .replace(/[\uFF10-\uFF19]/g, ch => String.fromCharCode(ch.charCodeAt(0) - 0xFEE0))
    .replace(/[\uFF0E\u3002]/g, '.')
    .replace(/[\uFF0D\u2013\u2014\u2212]/g, '-')
    .replace(/[\uFF0C\u3001]/g, ',')
    .replace(/\uFF1A/g, ':')
    .trim();
}

// "1", "0.5", "-3" -> a number; 0/1 are also offered as a switch when the documentation says so.
function inferKind(value) {
  const text = String(value).trim();
  if (/^".*"$/.test(text)) return 'quoted';
  if (/^-?\d+$/.test(text)) return 'int';
  if (/^-?\d*\.\d+$/.test(text)) return 'float';
  return 'text';
}

//By leewheel 2026-11-03 数值类型的值先做全角→半角归一化（中文输入法常打出"１．２６"），
// 文本类型保持原样（不能把玩家的中文句号/顿号改掉）。
//By leewheel 20261120 time 也算数值类：时段起点只有 HH:MM 一种写法，全角冒号要能归一
const NUMERIC_KINDS = ['bool', 'int', 'float', 'ids', 'time'];
function validate(kind, value, choices) {
  const text = NUMERIC_KINDS.includes(kind) ? normalizeNumber(value) : String(value ?? '').trim();
  if (/[\r\n]/.test(text)) return '一个值不能跨多行。';
  if (text.length > 400) return '这个值太长了。';
  switch (kind) {
    case 'bool': return ['0', '1'].includes(text) ? null : '只能是 0 或 1。';
    case 'int': return /^-?\d{1,12}$/.test(text) ? null : '应为整数。';
    //By leewheel 2026-11-03 小数位从 6 放宽到 10：配置里本身就有 Rate.XP.Kill = 1.0909091 这种 7 位、
    // Rate.XP.Kill.WotLK = 0.90909094 这种 8 位的值，旧上限会把合法的原值也判成"不是数字"。
    case 'float': return /^-?\d{1,12}(\.\d{1,10})?$/.test(text) ? null : '应为一个数字。';
    case 'ids': return /^(\d+(\s*,\s*\d+)*)?$/.test(text) ? null : '应为逗号分隔的数字。';
    //By leewheel 20261120 时段起点：只收 24 小时制 HH:MM（"6:00" 也放行），避免玩家填"5点半"后以为设好了
    case 'time': return /^([01]?\d|2[0-3]):[0-5]\d$/.test(text) ? null : '应为 24 小时制时间，例如 06:00。';
    case 'quoted': return text.includes('"') ? '引号会自动加上：只填内容即可。' : null;
    case 'choice': return (choices || []).some(choice => String(choice.value) === text) ? null : '请从列出的值里选一个。';
    default: return text.includes('"') && !/^".*"$/.test(text) ? '引号不配对。' : null;
  }
}

// Documentation of every key, from the .conf.dist next to the file:
//   AzerothCore style:  #    Rate.XP.Kill / #        Description: ... / #        Default: 1
//   short style:        # Enable randombot system  (the comment lines right above the key)
function parseDocs(text) {
  const docs = new Map();
  const lines = text.split(/\r?\n/);
  let block = [];
  const flush = () => {
    if (!block.length) return;
    const keys = [];
    let description = [];
    let defaults = [];
    let mode = '';
    for (const raw of block) {
      const line = raw.replace(/^#/, '');
      const header = /^\s{3,5}([A-Za-z][A-Za-z0-9_.-]+)\s*$/.exec(line);
      if (header && !mode) { keys.push(header[1]); continue; }
      const field = /^\s+(Description|Default|Example|Important|Note):\s*(.*)$/.exec(line);
      if (field) { mode = field[1]; (mode === 'Default' ? defaults : description).push(mode === 'Description' || mode === 'Default' ? field[2] : `${field[1]}: ${field[2]}`); continue; }
      if (mode) (mode === 'Default' ? defaults : description).push(line.trim());
    }
    const entry = { description: description.filter(Boolean).join(' ').replace(/\s+/g, ' ').trim(), defaults: defaults.filter(Boolean).join(' ').replace(/\s+/g, ' ').trim() };
    for (const key of keys) if (entry.description) docs.set(key, entry);
  };
  let pending = [];
  for (const line of lines) {
    if (/^\s*#/.test(line)) { block.push(line.trim()); pending.push(line.replace(/^\s*#+\s?/, '').trim()); continue; }
    flush();
    block = [];
    const match = LINE.exec(line);
    if (match && !docs.has(match[2])) {
      const text = pending.filter(item => item && !/^[#=\-*]+$/.test(item)).join(' ').trim();
      if (text && text.length < 600) docs.set(match[2], { description: text, defaults: '' });
    }
    if (line.trim()) pending = [];
  }
  flush();
  return docs;
}

function parseValues(text) {
  const values = new Map();
  let section = '';
  let banner = -10;
  text.split(/\r?\n/).forEach((line, index) => {
    // A section title sits right under a line of #: "####...", "# SUMMON OPTIONS" (the index at the top
    // of a file lists the same names, but not under a banner).
    if (/^\s*#{10,}\s*$/.test(line)) { banner = index; return; }
    const header = index - banner <= 2 ? /^\s*#\s{0,6}([A-Z][A-Z0-9 &/()-]{2,}?)\s*#*\s*$/.exec(line) : null;
    if (header && header[1].trim() !== 'SECTION INDEX') section = header[1].trim();
    const match = LINE.exec(line);
    if (match && !values.has(match[2])) values.set(match[2], { value: match[4], line: index, section });
  });
  return values;
}

class ServerConfig {
  constructor(root) {
    this.root = path.resolve(root);
  }

  resolve(relative) {
    const file = path.resolve(this.root, relative);
    //By leewheel 2026-11-02 根目录本身也算合法（与 server-control 保持一致）
    if (file !== this.root && !file.startsWith(this.root + path.sep)) throw new Error('Path outside the repack folder.');
    return file;
  }

  exists(relative) { return fs.existsSync(this.resolve(relative)); }

  // Every editable .conf, with the file its defaults and documentation come from.
  async files() {
    const found = [];
    const layout = serverLayout(this.root);
    const configs = layout.configs;
    const modules = layout.modules;
    const add = (id, relative, dist, scope) => {
      if (!this.exists(relative) || found.some(file => file.id === id)) return;
      found.push({ id, name: id, path: relative, dist: dist && this.exists(dist) ? dist : '', scope, template: relative.startsWith('Settings/') });
    };
    for (const name of TEMPLATED) add(name, `Settings/${name}.template`, `${configs}/${name === 'coa.conf' ? 'modules/' : ''}${name}.dist`, 'server');
    for (const [folder, scope] of [[modules, 'server'], ['CoA-Bots/Core/configs/modules', 'bots']]) {
      const entries = await fsp.readdir(this.resolve(folder)).catch(() => []);
      for (const name of entries.filter(item => /\.conf$/i.test(item)).sort()) {
        if (GENERATED.has(name) || TEMPLATED.has(name)) continue;
        // The bot server copies the repack's module files over its own at every start: those are edited at the source.
        if (scope === 'bots' && this.exists(`${modules}/${name}`) && name !== 'playerbots.conf') continue;
        add(name, `${folder}/${name}`, `${folder}/${name}.dist`, scope);
      }
    }
    for (const name of TEMPLATED) add(name, `${configs}/${name === 'coa.conf' ? 'modules/' : ''}${name}`, `${configs}/${name === 'coa.conf' ? 'modules/' : ''}${name}.dist`, 'server');
    return found;
  }

  async file(id) {
    const file = (await this.files()).find(item => item.id === id);
    if (!file) throw new Error('This settings file is not part of the repack.');
    return file;
  }

  async read(relative) {
    const target = this.resolve(relative);
    const stat = await fsp.stat(target);
    if (stat.size > MAX_FILE) throw new Error('This settings file is too large to edit here.');
    return fsp.readFile(target, 'utf8');
  }

  // Keys another part of the repack writes at every start: shown, but changing them would be lost.
  managed(fileId) {
    return (CATALOG.managed || []).filter(rule => rule.file === fileId && this.exists(rule.when));
  }

  // The curated settings with their current values, for the files this repack has.
  async overview() {
    const files = await this.files();
    const cache = new Map();
    const valuesOf = async fileId => {
      if (!cache.has(fileId)) {
        const file = files.find(item => item.id === fileId);
        cache.set(fileId, file ? parseValues(await this.read(file.path)) : null);
      }
      return cache.get(fileId);
    };
    const settings = [];
    for (const setting of CATALOG.settings) {
      const values = await valuesOf(setting.file);
      const current = values?.get(setting.key);
      if (!current) {
        //By leewheel 20261215 bug_227「鲜活世界的设置没有了」：鲜活世界的选项来自清单，
      // 老的本机 playerbots.conf 里可能还没有这些键（新版本加的）。以前缺键就整项跳过，
      // 于是「鲜活世界」那一整个设置区在玩家那里直接消失 —— 设置页看起来像被更新删了。
      // 现在：文件在就按清单的默认值把它们照常列出来（改哪项才写哪项，其他原样不动）；
      // 文件本身不在时仍然跳过（没有可写的地方，硬列只会点保存报错）。
        if (!setting.living || !values) continue;
        settings.push({ ...setting, value: setting.default, missing: true });
        continue;
      }
      settings.push({ ...setting, value: setting.kind === 'quoted' ? current.value.replace(/^"|"$/g, '') : current.value });
    }
    const changes = (await readJson(this.resolve(CHANGES))) || {};
    return {
      files: files.map(({ id, name, path: relative, scope, template }) => ({ id, name, path: relative, scope, template })),
      groups: CATALOG.groups,
      sections: CATALOG.sections || [],
      when: CATALOG.when,
      settings,
      // A recipe shows when the keys it needs are there (all of them unless it names its own); the others it sets are
      // left out on an older package.
      recipes: CATALOG.recipes.filter(recipe => (recipe.needs || Object.keys(recipe.changes)).every(key => settings.some(setting => setting.key === key))),
      overrides: CATALOG.overrides,
      changed: Object.keys(changes).length,
      bots: this.exists('CoA-Bots/coa_bots.py') || this.exists('configs/modules/playerbots.conf'),
    };
  }

  // The player's own values (a profile to export): the keys of the module files that differ from their .dist, and the
  // changes made through the launcher (templates included). Never a database line, a path of this folder or a key the
  // repack rewrites.
  async profile() {
    const folder = this.root.toLowerCase().replace(/\\/g, '/');
    const out = new Map();
    const keep = (file, key, value) => {
      const text = String(value).trim();
      if (SECRET.test(key) || text.toLowerCase().replace(/\\/g, '/').includes(folder) || this.managed(file).some(rule => rule.keys.includes(key))) return;
      out.set(`${file}|${key}`, { file, key, value: text });
    };
    for (const file of await this.files()) {
      if (file.template || !file.dist) continue;
      const mine = parseValues(await this.read(file.path));
      const shipped = parseValues(await this.read(file.dist));
      for (const [key, { value }] of mine) if (shipped.has(key) && shipped.get(key).value.trim() !== value.trim()) keep(file.id, key, value);
    }
    for (const [id, value] of Object.entries((await readJson(this.resolve(CHANGES))) || {})) { const [file, key] = id.split('|'); keep(file, key, value); }
    return [...out.values()];
  }

  // Every key of every settings file (the search of the settings page): its file, value, default and description.
  async index() {
    const list = [];
    for (const file of await this.files()) {
      const { entries } = await this.details(file.id).catch(() => ({ entries: [] }));
      for (const entry of entries) list.push({ file: file.id, key: entry.key, value: entry.value, default: entry.default, kind: entry.kind, section: entry.section, description: entry.description.slice(0, 600), locked: entry.locked, curated: entry.curated });
    }
    return list;
  }

  // Every key of one file, documented from its .dist; secrets are listed but never sent.
  async details(fileId) {
    const file = await this.file(fileId);
    const values = parseValues(await this.read(file.path));
    const docs = file.dist ? parseDocs(await this.read(file.dist)) : new Map();
    const defaults = file.dist ? parseValues(await this.read(file.dist)) : new Map();
    const locked = new Map(this.managed(fileId).flatMap(rule => rule.keys.map(key => [key, rule.reason])));
    const curated = new Map(CATALOG.settings.filter(setting => setting.file === fileId).map(setting => [setting.key, setting]));
    const entries = [];
    for (const [key, entry] of values) {
      const secret = SECRET.test(key);
      const doc = docs.get(key);
      const fallback = defaults.get(key)?.value;
      const kind = curated.get(key)?.kind || (['0', '1'].includes(entry.value.trim()) && (fallback === undefined || ['0', '1'].includes(fallback.trim())) && /enable|allow|disable|use|show|only|ignore|auto/i.test(`${key} ${doc?.description || ''}`) ? 'bool' : inferKind(entry.value));
      entries.push({
        key,
        value: secret ? '' : kind === 'quoted' ? entry.value.replace(/^"|"$/g, '') : entry.value,
        default: secret || fallback === undefined ? null : kind === 'quoted' ? fallback.replace(/^"|"$/g, '') : fallback,
        kind,
        section: entry.section,
        description: doc?.description || '',
        defaults: doc?.defaults || '',
        locked: secret ? 'secret' : locked.get(key) || '',
        curated: curated.has(key),
      });
    }
    return { file: { id: file.id, path: file.path, template: file.template, scope: file.scope }, entries };
  }

  // changes: [{ file, key, value }]. Nothing is written unless every value is valid.
  async save(changes, { record = true } = {}) {
    if (!Array.isArray(changes) || !changes.length || changes.length > 500) throw new Error('Nothing to save.');
    const files = await this.files();
    const byFile = new Map();
    const errors = {};
    for (const change of changes) {
      const file = files.find(item => item.id === change?.file);
      if (!file || !KEY.test(change.key || '')) { errors[change?.key || '?'] = '未知的设置项。'; continue; }
      if (SECRET.test(change.key)) { errors[change.key] = '数据库账号由整合包统一管理，不能在这里改。'; continue; }
      if (this.managed(file.id).some(rule => rule.keys.includes(change.key))) { errors[change.key] = '这一项每次启动都会被整合包改写。'; continue; }
      const curated = CATALOG.settings.find(setting => setting.file === file.id && setting.key === change.key);
      //By leewheel 2026-11-03 数值类型才归一化全角，文本类型原样保留
      const raw = String(change.value ?? '').trim();
      const kind = curated?.kind || change.kind || inferKind(raw);
      const text = NUMERIC_KINDS.includes(kind) ? normalizeNumber(change.value) : raw;
      //By leewheel 20261120 time 加入白名单：天气时段起点要按 HH:MM 校验，不能落到 text 的宽松分支
      const problem = validate(['bool', 'int', 'float', 'ids', 'time', 'quoted', 'choice', 'text'].includes(kind) ? kind : 'text', text, curated?.choices);
      if (problem) { errors[change.key] = problem; continue; }
      if (!byFile.has(file.id)) byFile.set(file.id, { file, pairs: new Map() });
      byFile.get(file.id).pairs.set(change.key, kind === 'quoted' ? `"${text}"` : text);
    }
    if (Object.keys(errors).length) {
      const error = new Error(`有些设置没能保存：${Object.entries(errors).map(([key, message]) => `${key}：${message}`).join(' ')}`);
      error.fields = errors;
      throw error;
    }
    const when = stamp();
    const written = [];
    const recorded = (await readJson(this.resolve(CHANGES))) || {};
    for (const { file, pairs } of byFile.values()) {
      const original = await this.read(file.path);
      const newline = original.includes('\r\n') ? '\r\n' : '\n';
      const lines = original.split(/\r?\n/);
      const missing = new Set(pairs.keys());
      for (let i = 0; i < lines.length; i++) {
        const match = LINE.exec(lines[i]);
        if (!match || !missing.has(match[2])) continue;
        lines[i] = `${match[1]}${match[2]}${match[3]}${pairs.get(match[2])}${match[5]}`;
        missing.delete(match[2]);
      }
      //By leewheel 20261215 配置里还没有这个键（例如老 playerbots.conf 没有新版本加的鲜活世界选项）：
      // 以前直接抛 Not found，玩家在设置页改了也存不进。现在没有同名键（不分大小写）就追加到文件末尾，
      // 有同名键（只是大小写不同）则不动，绝不造重复键。
      if (missing.size) {
        for (const key of [...missing]) {
          const present = lines.some(line => {
            const hit = LINE.exec(line);
            return hit && hit[2].toLowerCase() === key.toLowerCase();
          });
          if (present) { missing.delete(key); continue; }
          lines.push(`${key} = ${pairs.get(key)}`);
          missing.delete(key);
        }
      }
      if (missing.size) throw new Error(`Not found in ${file.name}: ${[...missing].join(', ')}.`);
      const updated = lines.join(newline);
      if (updated === original) continue;
      const backup = this.resolve(`${BACKUPS}/${when}/${file.path}`);
      await fsp.mkdir(path.dirname(backup), { recursive: true });
      await fsp.copyFile(this.resolve(file.path), backup);
      const target = this.resolve(file.path);
      await fsp.writeFile(`${target}.coa-tmp`, updated, 'utf8');
      await fsp.rename(`${target}.coa-tmp`, target);
      written.push(file.name);
      if (record) for (const [key, value] of pairs) recorded[`${file.id}|${key}`] = value;
    }
    if (record && written.length) await atomicJson(this.resolve(CHANGES), recorded);
    return { written, backup: written.length ? when : null };
  }

  // Copies of the files as they were before each save.
  async backups() {
    const folder = this.resolve(BACKUPS);
    const stamps = (await fsp.readdir(folder).catch(() => [])).filter(name => STAMP.test(name)).sort().reverse();
    const list = [];
    for (const name of stamps.slice(0, 50)) {
      const files = [];
      const walk = async (dir, prefix) => {
        for (const entry of await fsp.readdir(dir, { withFileTypes: true })) {
          if (entry.isDirectory()) await walk(path.join(dir, entry.name), `${prefix}${entry.name}/`);
          else files.push(`${prefix}${entry.name}`);
        }
      };
      await walk(path.join(folder, name), '');
      list.push({ id: name, files });
    }
    return list;
  }

  async restore(id) {
    if (!STAMP.test(String(id))) throw new Error('Unknown backup.');
    const backup = (await this.backups()).find(item => item.id === id);
    if (!backup) throw new Error('Unknown backup.');
    const known = new Set((await this.files()).map(file => file.path));
    const when = stamp();
    for (const relative of backup.files) {
      if (!known.has(relative)) continue;
      const current = this.resolve(`${BACKUPS}/${when}/${relative}`);
      await fsp.mkdir(path.dirname(current), { recursive: true });
      await fsp.copyFile(this.resolve(relative), current);
      await fsp.copyFile(this.resolve(`${BACKUPS}/${id}/${relative}`), this.resolve(relative));
    }
    return { restored: backup.files.length, backup: when };
  }

  // The changes made through the launcher, applied again to another install (an upgraded repack).
  async carryTo(target) {
    const recorded = (await readJson(this.resolve(CHANGES))) || {};
    const other = new ServerConfig(target);
    const files = new Set((await other.files()).map(file => file.id));
    const changes = [];
    const skipped = [];
    for (const [id, value] of Object.entries(recorded)) {
      const [file, key] = id.split('|');
      if (!files.has(file)) { skipped.push(key); continue; }
      const setting = CATALOG.settings.find(item => item.file === file && item.key === key);
      changes.push({ file, key, value: setting?.kind === 'quoted' ? value.replace(/^"|"$/g, '') : value, kind: setting?.kind || (/^".*"$/.test(value) ? 'quoted' : undefined) });
    }
    const applied = [];
    for (const change of changes) {
      try { await other.save([{ ...change, value: change.kind === 'quoted' ? change.value.replace(/^"|"$/g, '') : change.value }]); applied.push(change.key); }
      catch { skipped.push(change.key); }
    }
    return { applied, skipped };
  }

  // The values the player changed by hand, for a reinstall: a key of a module .conf that differs from the .dist it was
  // shipped with and, with the same release on both sides, a key of a Settings template that differs from the fresh
  // template. Database lines, values holding the old folder and keys the repack rewrites are left to the new install.
  async carryEdits(target, { sameRelease = false } = {}) {
    const other = new ServerConfig(target);
    const theirs = new Map((await other.files()).map(file => [file.id, file]));
    const folder = this.root.toLowerCase().replace(/\\/g, '/');
    const applied = [];
    const skipped = [];
    for (const file of await this.files()) {
      const twin = theirs.get(file.id);
      if (!twin || (file.template ? !sameRelease || !twin.template : !file.dist)) continue;
      const mine = parseValues(await this.read(file.path));
      const shipped = parseValues(await (file.template ? other.read(twin.path) : this.read(file.dist)));
      const present = parseValues(await other.read(twin.path));
      let list = [];
      for (const [key, { value }] of mine) {
        const text = value.trim();
        const reference = shipped.get(key)?.value.trim();
        if (reference === undefined || reference === text || !present.has(key) || present.get(key).value.trim() === text) continue;
        if (SECRET.test(key) || text.toLowerCase().replace(/\\/g, '/').includes(folder) || other.managed(file.id).some(rule => rule.keys.includes(key))) continue;
        const curated = CATALOG.settings.find(item => item.file === file.id && item.key === key);
        const kind = curated?.kind || (/^".*"$/.test(text) ? 'quoted' : undefined);
        list.push({ file: file.id, key, kind, value: kind === 'quoted' ? text.replace(/^"|"$/g, '') : text });
      }
      // One save per file (one backup); a refused value is left out and the rest saved.
      while (list.length) {
        try { await other.save(list, { record: false }); applied.push(...list.map(change => change.key)); break; }
        catch (error) {
          const refused = list.filter(change => !error.fields || error.fields[change.key]);
          skipped.push(...refused.map(change => change.key));
          list = list.filter(change => !refused.includes(change));
        }
      }
    }
    return { applied, skipped };
  }
}

module.exports = { ServerConfig, parseDocs, parseValues, validate, SECRET };
