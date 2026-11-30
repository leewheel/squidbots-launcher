'use strict';
//By leewheel 20261201 设置目录：server-settings.json 的精选设置 + 鲜活世界（living-world.json）的选项。
// 上游清单里的一项（option）会变成界面上的一个设置，落在「鲜活世界」这一区里，前端代码一行都不用改。
// 来源：Zyth45/squidbots-launcher 的 launcher/src/catalog.cjs（0.5.2），逻辑原样保留，注释改中文。
//
// 三条底线：
//  1. 绝不动玩家已有的值：每一项都有默认值；conf 里没有这一行就按默认显示，只有玩家真的改了才写入。
//  2. 格式不对的项一律丢掉并记进 refused，绝不猜。
//  3. 新功能的开关（键名以 .Enable/.Enabled 结尾）默认必须关，除非清单的 onByDefault 里点了名。
const BASE = require('./data/server-settings.json');
const LIVING = require('./data/living-world.json');

const TYPES = { bool: 'bool', int: 'int', float: 'float', choice: 'choice', text: 'quoted', ids: 'ids' };
const WHEN = new Set(Object.keys(BASE.when || {}));
const SECTION = { id: 'living', label: { en: 'Living world', fr: 'Monde vivant', ru: 'Живой мир', zh: '鲜活世界' } };

//By leewheel 20261201 本包服务端这一版（CoA Bots 3.3.1）还没有的键：清单里有、配好的 conf 里没有。
// 这些键写进去服务端不认识（启动时会报未知配置项），所以先在界面上隐起来，不让玩家改。
// 判断依据：把这批键逐个去 configs/modules/playerbots.conf 里查过，全都没有。
// 将来模块升到 3.3.2 / 3.4，从这里删掉对应行就会自动显示出来，配方和清单本身不用动。
const NOT_IN_THIS_CORE = new Set([
  // 3.3.2 新增
  'AiPlayerbot.CoaLive.QuestFollowNotice',
  'AiPlayerbot.CoaLive.InviteFinderLevel',
  // 3.4：IA MIND+（接 Ollama 的聊天机器人）
  'AiPlayerbot.CoaMind.Enable',
  'AiPlayerbot.CoaMind.Group',
  'AiPlayerbot.CoaMind.FloorSeconds',
  'AiPlayerbot.CoaMind.PartyPaceSeconds',
  'AiPlayerbot.CoaMind.Hold',
  'AiPlayerbot.CoaMind.HoldSeconds',
  'AiPlayerbot.CoaMind.Actions',
  'AiPlayerbot.CoaMind.Events',
  // 3.4：物品轨迹、高风险击杀奖励、高阶上限保留专业
  'AiPlayerbot.CoaEconomy.ItemTrail.Enable',
  'AiPlayerbot.CoaEconomy.ItemTrail.MinQuality',
  'AiPlayerbot.CoaEconomy.HighRiskReward.Enable',
  'AiPlayerbot.CoaEconomy.HighRiskReward.Item',
  'AiPlayerbot.CoaEconomy.HighRiskReward.KillsPerDay',
  'AiPlayerbot.CoaEconomy.HighRiskReward.CopperPerLevelPerDay',
  'AiPlayerbot.CoaEconomy.HighRiskReward.RekillMinutes',
  'AiPlayerbot.CoaEconomy.Professions.KeepOnHigherCap',
]);

const text = value => (typeof value === 'string' ? { en: value } : value && typeof value === 'object' && typeof value.en === 'string' ? value : null);

// The reason an option is refused, or null.
// A switch of a new feature (a key ending in .Enable or .Enabled) ships off: a default that turns it on is refused,
// unless the manifest names the key in onByDefault.
const SWITCH = /(^|.)Enabled?$/i;
const asText = value => (value === true ? '1' : value === false ? '0' : value === undefined || value === null ? '' : String(value));

function problem(option, groups, keys, onByDefault = new Set()) {
  if (!option || typeof option !== 'object') return 'not an object';
  if (typeof option.key !== 'string' || !/^[A-Za-z0-9_.]+$/.test(option.key)) return 'key';
  if (typeof option.file !== 'string' || !/^[A-Za-z0-9_.-]+\.conf$/.test(option.file)) return 'file';
  if (!groups.has(option.group)) return `group ${option.group}`;
  if (!TYPES[option.type]) return `type ${option.type}`;
  if (option.when !== undefined && !WHEN.has(option.when)) return `when ${option.when}`;
  if (!text(option.label)) return 'label (en)';
  if (option.help !== undefined && !text(option.help)) return 'help (en)';
  if (keys.has(`${option.file}\u0000${option.key}`)) return 'key already in the catalog';
  const value = asText(option.default);
  // A text or a list may default to empty; every other type needs a value.
  if (option.default === undefined || option.default === null || (value === '' && !['text', 'ids'].includes(option.type))) return 'default';
  if (option.type === 'bool' && !['0', '1'].includes(value)) return 'default (0 or 1)';
  if (['int', 'float'].includes(option.type)) {
    const number = Number(value);
    if (!Number.isFinite(number) || (option.type === 'int' && !Number.isInteger(number))) return 'default (number)';
    if ((option.min !== undefined && number < option.min) || (option.max !== undefined && number > option.max)) return 'default (out of min/max)';
  }
  if (option.type === 'choice') {
    if (!Array.isArray(option.choices) || !option.choices.length || option.choices.some(choice => choice?.value === undefined || !text(choice.label))) return 'choices';
    if (!option.choices.some(choice => String(choice.value) === value)) return 'default (not one of the choices)';
  }
  if (SWITCH.test(option.key) && !['0', 'false'].includes(value.toLowerCase()) && !onByDefault.has(option.key)) return 'a new feature ships off (default 0), or is named in onByDefault';
  if (option.slider !== undefined) {
    // slider { step, marks?, unit? }: an int shown as a bar from min to max; the default and every mark on a step.
    const s = option.slider;
    const onStep = number => Number.isInteger(number) && number >= option.min && number <= option.max && (number - option.min) % s.step === 0;
    if (option.type !== 'int' || !Number.isInteger(option.min) || !Number.isInteger(option.max) || option.max <= option.min) return 'slider (an int with min and max)';
    if (!s || typeof s !== 'object' || !Number.isInteger(s.step) || s.step < 1) return 'slider step';
    if (!onStep(Number(value))) return 'slider (default on a step)';
    if (s.marks !== undefined && (!Array.isArray(s.marks) || s.marks.some(mark => !onStep(mark)))) return 'slider marks';
    if (s.unit !== undefined && (typeof s.unit !== 'string' || s.unit.length > 4)) return 'slider unit';
  }
  return null;
}

function build(base = BASE, living = LIVING) {
  // section: where the group's tab goes, "living" (the Living world section, by default) or "bots" (the Bots section,
  // after Dungeon Clear). A group with another section is left out, and so are its options.
  const groups = (living.groups || []).filter(group => group && typeof group.id === 'string' && text(group.label) && !base.groups.some(item => item.id === group.id) && [undefined, 'living', 'bots'].includes(group.section))
    .map(group => ({ id: group.id, icon: group.icon || 'globe', label: text(group.label) }));
  const sectionOf = Object.fromEntries((living.groups || []).filter(group => group && typeof group.id === 'string').map(group => [group.id, group.section || 'living']));
  const ids = new Set(groups.map(group => group.id));
  const keys = new Set(base.settings.map(setting => `${setting.file}\u0000${setting.key}`));
  const refused = [];
  const onByDefault = new Set(living.onByDefault || []);
  // onInCore: switches the core itself turns on (its code and conf.dist say 1). The manifest only shows that default; no
  // master is asked, as the launcher writes nothing for them.
  const onInCore = new Set(living.onInCore || []);
  const hiddenSettings = [];
  const settings = [];
  for (const option of living.options || []) {
    const why = problem(option, ids, keys, new Set([...onByDefault, ...onInCore]));
    if (why) { refused.push(`${option?.key || '?'}: ${why}`); continue; }
    keys.add(`${option.file}\u0000${option.key}`);
    const setting = { key: option.key, file: option.file, group: option.group, living: true, kind: TYPES[option.type], when: option.when || 'restart', default: asText(option.default), label: text(option.label) };
    if (option.help !== undefined) setting.help = text(option.help);
    if (option.min !== undefined) setting.min = option.min;
    if (option.max !== undefined) setting.max = option.max;
    if (option.slider !== undefined) setting.slider = { step: option.slider.step, marks: option.slider.marks || [], unit: option.slider.unit || '' };
    if (option.type === 'choice') setting.choices = option.choices.map(choice => ({ value: String(choice.value), label: text(choice.label) }));
    for (const field of ['onlyWhen', 'idleWhen']) if (option[field] !== undefined) setting[field] = option[field];
    if (option.classic === false) setting.notClassic = true;
    // hidden: checked and kept in the manifest, not shown to the players yet (a feature waiting for a decision).
    // hidden：清单里标了隐藏的（功能还没定），以及本包服务端这一版还不认识的键（NOT_IN_THIS_CORE）。
    if (option.hidden === true || NOT_IN_THIS_CORE.has(option.key)) { hiddenSettings.push(setting); continue; }
    settings.push(setting);
  }
  // onlyWhen { key, values }: the option is shown only while that bool or choice setting holds one of the values (hidden
  // otherwise). idleWhen { key, values }: the option has no effect while that setting holds one of the values (shown
  // greyed). Both become the catalog's offWhen.
  for (const setting of [...settings, ...hiddenSettings]) {
    for (const field of ['onlyWhen', 'idleWhen']) {
      const rule = setting[field];
      if (rule === undefined || (!settings.includes(setting) && !hiddenSettings.includes(setting))) continue;
      delete setting[field];
      const other = [...base.settings, ...settings, ...hiddenSettings].find(item => item.key === rule?.key);
      const all = other?.kind === 'bool' ? ['0', '1'] : other?.kind === 'choice' ? other.choices.map(choice => String(choice.value)) : null;
      const values = Array.isArray(rule?.values) ? rule.values.map(asText) : [];
      if (!all || !values.length || values.some(value => !all.includes(value)) || setting.offWhen) {
        refused.push(`${setting.key}: ${field} (a bool or choice key, and some of its values; one rule per option)`);
        for (const list of [settings, hiddenSettings]) if (list.includes(setting)) list.splice(list.indexOf(setting), 1);
        continue;
      }
      if (field === 'onlyWhen') { setting.offWhen = { key: rule.key, values: all.filter(value => !values.includes(value)) }; setting.hideOff = true; }
      else { setting.offWhen = { key: rule.key, values }; setting.idleRule = true; }
    }
  }
  // A switch of onByDefault must sit under a master switch that is off by default: an idleWhen on that master, idle at
  // its default 0. Nothing runs until the player turns the master on.
  for (const setting of [...settings, ...hiddenSettings]) {
    if (!onByDefault.has(setting.key) || !SWITCH.test(setting.key) || setting.default === '0') continue;
    const master = [...base.settings, ...settings, ...hiddenSettings].find(item => item.key === setting.offWhen?.key);
    const rule = setting.idleRule;
    if (!rule || !master || master.default !== '0' || !setting.offWhen.values.includes('0')) {
      refused.push(`${setting.key}: onByDefault needs idleWhen on a master switch off by default`);
      for (const list of [settings, hiddenSettings]) if (list.includes(setting)) list.splice(list.indexOf(setting), 1);
    }
  }
  for (const setting of [...settings, ...hiddenSettings]) delete setting.idleRule;
  const used = groups.filter(group => sectionOf[group.id] === 'living' && settings.some(setting => setting.group === group.id));
  const inBots = groups.filter(group => sectionOf[group.id] === 'bots').map(group => group.id);
  const baseSections = (base.sections || []).map(section => {
    if (section.id !== 'bots' || !inBots.length) return section;
    const at = section.groups.indexOf('dungeonclear');
    const list = [...section.groups];
    list.splice(at < 0 ? list.length : at + 1, 0, ...inBots);
    return { ...section, groups: list };
  });
  return {
    ...base,
    groups: [...base.groups, ...groups],
    settings: [...base.settings, ...settings],
    sections: used.length ? [...baseSections, { ...SECTION, groups: groups.filter(group => sectionOf[group.id] === 'living').map(group => group.id) }] : baseSections,
    // A pack may also set a key of the main catalog that a Living world option needs (for example the bots' online
    // rotation for the density); Classic is made from the manifest only, so it never touches those.
    packs: packsOf(living, settings, refused, base.settings, new Set(hiddenSettings.map(item => item.key))),
    refused,
    hidden: hiddenSettings.map(setting => setting.key),
  };
}

// The reason a value does not fit a setting, or null.
function valueProblem(setting, value) {
  if (/[\r\n"]/.test(value)) return 'no quotes or line breaks';
  if (setting.kind === 'bool') return ['0', '1'].includes(value) ? null : 'expected 0 or 1';
  if (setting.kind === 'choice') return setting.choices.some(choice => choice.value === value) ? null : 'not one of the choices';
  if (['int', 'float'].includes(setting.kind)) {
    const number = Number(value);
    if (value === '' || !Number.isFinite(number) || (setting.kind === 'int' && !Number.isInteger(number))) return 'expected a number';
    if ((setting.min !== undefined && number < setting.min) || (setting.max !== undefined && number > setting.max)) return 'out of min/max';
  }
  return null;
}

// Packs: a set of recommended values of the manifest's options, prepared by one click of the player (never applied by
// itself). A pack with a key that is not an option of the manifest, or a value that does not fit, is refused whole.
// Classic: the bots as before 3.0, every Living world option back to its default (made by the launcher, never written
// in the manifest).
const CLASSIC = {
  id: 'classic',
  title: { en: 'Classic', fr: 'Classique', ru: 'Классика', zh: '经典' },
  summary: { en: 'The bots as you know them: every living world feature off (the defaults).', fr: 'Les bots comme tu les connais : toutes les fonctions du monde vivant coupées (les valeurs par défaut).', ru: 'Боты как прежде: все функции «Живого мира» выключены (значения по умолчанию).', zh: '你熟悉的机器人：所有鲜活世界功能关闭（默认值）。' },
};

//By leewheel 20261201 推荐值包（packs）：一键备好一组清单选项的值，由玩家自己点，绝不自动套用。
// hiddenKeys：被隐藏的选项（服务端这个版本还没有的键，比如 CoA Bots 3.4 的 CoaMind.* / ItemTrail.*）。
// 包里点到被隐藏的键不算错 —— 跳过即可，否则整个包会因为一个服务端还不认识的键被整包丢掉。
function packsOf(living, settings, refused, baseSettings = [], hiddenKeys = new Set()) {
  // classic: false 的项不进「经典」包（玩家在 3.0 之前可能已经设过，经典包不许重置它）。
  const classic = settings.filter(setting => !setting.notClassic);
  const packs = classic.length ? [{ ...CLASSIC, builtin: true, changes: Object.fromEntries(classic.map(setting => [setting.key, setting.default])) }] : [];
  for (const pack of living.packs || []) {
    if (!pack || typeof pack.id !== 'string' || !/^[a-z0-9-]+$/.test(pack.id) || !text(pack.title) || !pack.changes || typeof pack.changes !== 'object' || packs.some(item => item.id === pack.id)) {
      refused.push(`pack ${pack?.id || '?'}: id, title and changes`);
      continue;
    }
    if (pack.id === CLASSIC.id) { refused.push('pack classic: made by the launcher'); continue; }
    const changes = {};
    let why = null;
    for (const [key, raw] of Object.entries(pack.changes)) {
      if (hiddenKeys.has(key)) continue;
      const setting = settings.find(item => item.key === key) || baseSettings.find(item => item.key === key);
      const bad = setting ? valueProblem(setting, asText(raw)) : 'not an option of the manifest or the catalog';
      if (bad) { why = `${key}: ${bad}`; break; }
      changes[key] = asText(raw);
    }
    // 标了「即将推出」（soon）的包灰着显示、可以是空的、不能套用。
    if (why || (!Object.keys(changes).length && pack.soon !== true)) { refused.push(`pack ${pack.id}: ${why || 'no changes'}`); continue; }
    packs.push({ id: pack.id, title: text(pack.title), summary: text(pack.summary) || { en: '' }, changes, ...(pack.soon === true ? { soon: true } : {}) });
  }
  return packs;
}

module.exports = build();
module.exports.build = build;
