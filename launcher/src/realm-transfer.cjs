'use strict';
//By leewheel 2026年12月7日 角色转服（Realm transfer）
//
// 目的：把某个账号在【一个国度】上的角色，搬到【另一个国度】上去。
// 五个国度共用同一个 acore_auth 账号库（账号天然在各国度都存在），所以「转服」就是把角色的
// 个人数据从源国度的 acore_characters* 库搬到目标国度的 acore_characters* 库。
//
// 🔴 铁律（老大 2026-12-07 明确要求）：
//   只转【属于角色个人】的数据 —— 角色本体、金币、装备、背包 / 银行 / 仓库物品、完成的任务、
//   获得的成就、天赋、技能、声望、宠物、邮件、COA 各系统进度；
//   **绝不转移公会、好友 / 屏蔽、组队、私人频道、竞技场队伍等任何社交关系**。
//   这条由表清单本身保证（来源 = 核心 PlayerDump.cpp 的 DumpTables[]/BaseTables[] +
//   CoAPtrCharacterCopy.cpp 注册的 COA 角色表），它们**天然不含** character_social /
//   guild_member / group_member / groups / arena_team_member / channels 等社交表。
//
// 为什么用离线 SQL（不是指挥世界服跑 .pdump）：
//   老大要的是启动器上一个按钮就能用。离线 SQL 不要求世界服在跑、能一次搬多个角色、能备份能恢复，
//   而且表清单与 guid 重映射规则**逐条照抄核心源码**，语义与核心 `.pdump write|load` 一致。
//   代价：执行时必须【源国度和目标国度都停止】——世界服正加载着角色时改库会把数据弄坏。
//
// 备份与恢复：转服前把源角色逐表导出成一份 .sql（存 Backups\transfers\），UI 上的「恢复」
//   把它导回源库，角色即回到原国度。
const fs = require('node:fs');
const fsp = require('node:fs/promises');
const path = require('node:path');
const { spawn } = require('node:child_process');

// ------------------------------------------------------------------
// 国度 → 库名 / 显示名（与 realms.cjs 的 MODES 对齐；coa 是主服）
// ------------------------------------------------------------------
const REALMS = {
  coa: { title: 'Conquest of Azeroth', characters: 'acore_characters' },
  wildcard: { title: 'Darkmoon (Wildcard)', characters: 'acore_characters_wildcard' },
  reborn: { title: 'WCR', characters: 'acore_characters_reborn' },
  dawnrise: { title: 'Dawnrise (Free Pick)', characters: 'acore_characters_dawnrise' },
  living: { title: 'Malfurion', characters: 'acore_characters_living' },
};
const REALM_KEYS = Object.keys(REALMS);
const isRealmKey = key => typeof key === 'string' && Object.prototype.hasOwnProperty.call(REALMS, key);
const charactersDb = key => {
  if (!isRealmKey(key)) throw new Error(`未知的国度：${key}`);
  return REALMS[key].characters;
};
const BACKUP_DIR = root => path.join(root, 'Backups', 'transfers');

// ------------------------------------------------------------------
// 表清单（逐条对照核心源码；kind 决定取行方式与要重映射的列）
//   kind = 'char'     取行 WHERE guid = <角色>            （DTT_CHAR_TABLE）
//   kind = 'owner'    取行 WHERE owner = <角色>           （DTT_PET：character_pet）
//   kind = 'mail'     取行 WHERE receiver = <角色>        （DTT_MAIL：mail 主表）
//   kind = 'bank'     取行 WHERE owner_id = <角色> AND owner_kind = 0（CoAPtrCharacterCopy 银行表）
//   kind = 'item'     取行 WHERE <物品列> IN (<角色物品集合>)（DTT_ITEM_GIFT / DTT_ITEM_TABLE）
//   kind = 'mailitem' 取行 WHERE mail_id IN (<角色邮件集合>)（DTT_MAIL_ITEM）
//   kind = 'pettable' 取行 WHERE guid IN (<角色宠物集合>) （DTT_PET_TABLE）
//   itemWhere 用于非主表的「物品列」名（默认 item_guid）
//   guidCols：值改成【新角色 guid】的列（核心 GUID_TYPE_CHAR）
//   itemCols：值改成【新物品 guid】的列（核心 GUID_TYPE_ITEM）
//   petCols / mailCols / eqsetCols：改成新宠物 / 邮件 / 套装编号
// 注意：核心对某些表的物品列**不做**重映射（如 character_aura.itemGuid、
//   character_spell_cooldown.item），这里也一律不改，保持与核心 .pdump 结果一致。
// ------------------------------------------------------------------
const COA_CHAR_TABLES = [
  'character_appearance', 'character_appearance_outfit', 'character_appearance_settings',
  'character_ascension_state', 'character_brew_of_the_month', 'character_callboard_contract',
  'character_manastorm_completed_depth', 'character_manastorm_completion_reward_state',
  'character_manastorm_pending_currency', 'character_manastorm_pending_experience',
  'character_manastorm_pending_unlock', 'character_manastorm_progress', 'character_manastorm_reward_state',
  'character_manastorm_stage_receipt', 'character_manastorm_unlock', 'character_manastorm_weekly_cache',
  'character_settings', 'character_worldforged_loot',
  'ascension_manastorm_bonus', 'ascension_manastorm_clear', 'ascension_manastorm_loadout',
  'ascension_manastorm_xp', 'manastorm_weekly_cache_lockout', 'coa_build_creator_active',
  'coa_challenge_completion', 'coa_challenge_failure', 'coa_character_challenge', 'coa_character_condition',
  'coa_character_fatigue', 'coa_character_gamemode', 'coa_character_gamemode_lives',
  'coa_character_objective', 'coa_character_survival', 'coa_custom_trial', 'coa_custom_trial_active',
  'coa_custom_trial_completion', 'coa_custom_trial_entry', 'coa_custom_trial_vote', 'coa_mystic_enchant',
  'coa_mystic_enchant_known', 'coa_mystic_enchant_slot', 'coa_mythic_best', 'coa_mythic_weekly',
  'mod_craftsmans_codex',
];
const CORE_CHAR_TABLES = [
  'character_account_data', 'character_achievement', 'character_achievement_progress',
  'character_action', 'character_aura', 'character_declinedname', 'character_glyphs',
  'character_homebind', 'character_queststatus', 'character_queststatus_daily',
  'character_queststatus_weekly', 'character_queststatus_monthly', 'character_queststatus_seasonal',
  'character_queststatus_rewarded', 'character_reputation', 'character_skills', 'character_spell',
  'character_spell_cooldown', 'character_talent',
];

function equipSetItemCols() {
  const cols = [];
  for (let i = 0; i < 19; i++) cols.push(`item${i}`);   // EQUIPMENT_SLOT_END = 19
  return cols;
}

const TRANSFER_TABLES = [];
for (const table of [...CORE_CHAR_TABLES, ...COA_CHAR_TABLES]) TRANSFER_TABLES.push({ table, kind: 'char', guidCols: ['guid'] });
TRANSFER_TABLES.push(
  { table: 'character_inventory', kind: 'char', guidCols: ['guid'], itemCols: ['item', 'bag'] },     // DTT_INVENTORY
  { table: 'character_pet', kind: 'owner', guidCols: ['owner'], petCols: ['id'] },                   // DTT_PET
  { table: 'character_pet_declinedname', kind: 'owner', guidCols: ['owner'], petCols: ['id'] },      // DTT_PET
  { table: 'pet_aura', kind: 'pettable', petCols: ['guid'] },                                        // DTT_PET_TABLE
  { table: 'pet_spell', kind: 'pettable', petCols: ['guid'] },                                       // DTT_PET_TABLE
  { table: 'pet_spell_cooldown', kind: 'pettable', petCols: ['guid'] },                              // DTT_PET_TABLE
  { table: 'mail', kind: 'mail', guidCols: ['receiver'], mailCols: ['id'] },                         // DTT_MAIL
  { table: 'mail_items', kind: 'mailitem', guidCols: ['receiver'], itemCols: ['item_guid'], mailCols: ['mail_id'] }, // DTT_MAIL_ITEM
  { table: 'character_gifts', kind: 'item', guidCols: ['guid'], itemCols: ['item_guid'] },           // DTT_ITEM_GIFT（WHERE 仅 item_guid IN，无角色列过滤）
  { table: 'character_equipmentsets', kind: 'char', guidCols: ['guid'], eqsetCols: ['setguid'], itemCols: equipSetItemCols() }, // DTT_EQSET_TABLE
  { table: 'character_item_scaling', kind: 'item', itemCols: ['item_guid'] },                        // RegisterItemTable(无角色列)
  { table: 'coa_mc_fire_lord_cache_tier', kind: 'item', itemWhere: 'ItemGuid', itemCols: ['ItemGuid'] }, // RegisterItemTable(无角色列)
  { table: 'ascension_manastorm_cache', kind: 'item', itemWhere: 'item', itemCols: ['item'], guidCols: ['guid'], charFilter: 'guid' }, // RegisterItemTable(item, guid)
  { table: 'coa_character_looted_item', kind: 'item', itemWhere: 'itemGuid', itemCols: ['itemGuid'], guidCols: ['guid'], charFilter: 'guid' }, // RegisterItemTable(itemGuid, guid)
  // 银行表（RegisterOwnedTable：owner_id + owner_kind = 0）
  { table: 'mod_ascension_bank_tab', kind: 'bank', guidCols: ['owner_id'] },
  { table: 'mod_ascension_bank_money', kind: 'bank', guidCols: ['owner_id'] },
  { table: 'mod_ascension_bank_item', kind: 'bank', guidCols: ['owner_id'], itemCols: ['item_guid'] },
);
// 物品主表（item_instance）：行按 owner_guid 取，主键 guid 重映射；它不算在 TRANSFER_TABLES 里，
// 由 moveOne / backup / delete 三处分别显式处理，语义最清楚。
const ITEM_TABLE = 'item_instance';

// ------------------------------------------------------------------
// MySQL / mysqldump 调用（复用整合包自带的工具与 admin-client.ini 凭据）
// ------------------------------------------------------------------
function connectInfo(root) {
  const settings = JSON.parse(fs.readFileSync(path.join(root, 'Settings', 'repack.json'), 'utf8').replace(/^\ufeff/, ''));
  const port = Number(settings.mysqlPort);
  if (!Number.isInteger(port) || port < 1024 || port > 65535) throw new Error('Settings/repack.json 里的数据库端口不合法。');
  const ini = path.join(root, 'mysql', 'admin-client.ini');
  const mysql = path.join(root, 'mysql', 'bin', 'mysql.exe');
  const dump = path.join(root, 'mysql', 'bin', 'mysqldump.exe');
  if (!fs.existsSync(mysql) || !fs.existsSync(dump)) throw new Error('这个整合包缺少 mysql / mysqldump 工具。');
  if (!fs.existsSync(ini)) throw new Error('请先启动过一次服务端：数据库凭据是首次启动时写下的。');
  return { port, ini, mysql, dump, args: [`--defaults-file=${ini}`, '--host=127.0.0.1', `--port=${port}`] };
}

function run(exe, args, { timeout = 300000 } = {}) {
  return new Promise((resolve, reject) => {
    const child = spawn(exe, args, { windowsHide: true, stdio: ['ignore', 'pipe', 'pipe'] });
    let out = '';
    let err = '';
    child.stdout.on('data', chunk => { out += chunk.toString('utf8'); });
    child.stderr.on('data', chunk => { err += chunk.toString('utf8'); });
    const timer = setTimeout(() => { try { child.kill(); } catch {} reject(new Error('数据库操作超时。')); }, timeout);
    child.once('error', error => { clearTimeout(timer); reject(error); });
    child.once('exit', code => {
      clearTimeout(timer);
      if (code === 0) resolve(out);
      else reject(new Error(String(err).trim().split(/\r?\n/).filter(Boolean).pop() || `数据库命令退出码 ${code}`));
    });
  });
}

// query 返回“按行拆好的数组”（去掉结尾空行），方便调用方直接 filter/map。
// -N -B 下每行是一行输出、字段用 \t 分隔；空结果就是空数组。
const query = async (root, sqlText, timeout) => {
  const out = await run(connectInfo(root).mysql, [...connectInfo(root).args, '-N', '-B', '--default-character-set=utf8mb4', '-e', sqlText], { timeout });
  return String(out).split(/\r?\n/).filter(line => line !== '');
};
const exec = (root, sqlText, timeout) => run(connectInfo(root).mysql, [...connectInfo(root).args, '--default-character-set=utf8mb4', '-e', sqlText], { timeout });
const columnList = async (root, sqlText) => (await query(root, sqlText)).map(line => String(line).split('\t')[0].trim()).filter(item => /^\d+$/.test(item));

// ------------------------------------------------------------------
// 列出某账号在【各国度】的角色（不同国度分开列表）
// ------------------------------------------------------------------
async function listAccountCharacters(root, username) {
  const login = String(username || '').trim().toUpperCase();
  if (!/^[A-Z0-9]{2,20}$/.test(login)) throw new Error('账号名不合法（2-20 位字母或数字）。');
  const [row] = await query(root, `SELECT id FROM acore_auth.account WHERE UPPER(username) = '${login}'`);
  const accountId = Number(String(row || '').trim());
  if (!accountId) throw new Error(`没有名为 ${login} 的账号。`);
  const realms = [];
  for (const key of REALM_KEYS) {
    const db = charactersDb(key);
    const [exists] = await query(root, `SELECT COUNT(*) FROM information_schema.SCHEMATA WHERE SCHEMA_NAME = '${db}'`);
    if (!Number(String(exists || '0').trim())) { realms.push({ key, title: REALMS[key].title, available: false, characters: [] }); continue; }
    const rows = await query(root, `SELECT guid, name, level, race, class, IFNULL(money,0), gender FROM ${db}.characters WHERE account = ${accountId} ORDER BY level DESC, name`);
    const characters = rows.filter(Boolean).map(line => {
      const [guid, name, level, race, cls, money, gender] = line.split('\t');
      return { guid: Number(guid), name, level: Number(level) || 0, race: Number(race) || 0, class: Number(cls) || 0, money: Number(money) || 0, gender: Number(gender) || 0 };
    });
    realms.push({ key, title: REALMS[key].title, available: true, characters });
  }
  return { account: login, accountId, realms };
}

// ------------------------------------------------------------------
// 转服
// ------------------------------------------------------------------
async function transfer(root, { username, from, to, guids, notify = () => {} } = {}) {
  const login = String(username || '').trim().toUpperCase();
  const srcKey = String(from || '');
  const dstKey = String(to || '');
  if (!isRealmKey(srcKey) || !isRealmKey(dstKey)) throw new Error('国度不合法。');
  if (srcKey === dstKey) throw new Error('来源国度与目标国度不能相同。');
  const srcDb = charactersDb(srcKey);
  const dstDb = charactersDb(dstKey);
  const want = [...new Set((Array.isArray(guids) ? guids : []).map(Number).filter(Number.isFinite))];
  if (!want.length) throw new Error('请至少选择一个要转服的角色。');
  if (want.length > 10) throw new Error('一次最多转 10 个角色。');

  const [accRow] = await query(root, `SELECT id FROM acore_auth.account WHERE UPPER(username) = '${login}'`);
  const accountId = Number(String(accRow || '').trim());
  if (!accountId) throw new Error(`没有名为 ${login} 的账号。`);

  const [dstExists] = await query(root, `SELECT COUNT(*) FROM information_schema.SCHEMATA WHERE SCHEMA_NAME = '${dstDb}'`);
  if (!Number(String(dstExists || '0').trim())) throw new Error('目标国度还没建立：请先在「国度」页里把它打开。');

  const picked = [];
  for (const guid of want) {
    const [row] = await query(root, `SELECT name FROM ${srcDb}.characters WHERE guid = ${guid} AND account = ${accountId}`);
    const charName = String(row || '').trim();
    if (!charName) throw new Error(`角色 ${guid} 不属于账号 ${login}，或已不存在。`);
    picked.push({ guid, name: charName });
  }
  const clashes = [];
  for (const { name } of picked) {
    const [row] = await query(root, `SELECT guid FROM ${dstDb}.characters WHERE name = '${name.replace(/'/g, "''")}'`);
    if (String(row || '').trim()) clashes.push(name);
  }
  if (clashes.length) throw new Error(`目标国度已有同名角色：${clashes.join('、')}。请换一个角色，或先在目标国度改掉同名角色。`);

  await fsp.mkdir(BACKUP_DIR(root), { recursive: true });
  const fileName = `transfer-${srcKey}-to-${dstKey}-${dateStamp()}.sql`;
  const backupFile = path.join(BACKUP_DIR(root), fileName);
  notify(`正在备份 ${picked.length} 个源角色…`);
  await backupCharacters(root, { db: srcDb, accountId, chars: picked, file: backupFile });

  const done = [];
  try {
    for (const item of picked) {
      notify(`正在搬运「${item.name}」…`);
      const moved = await moveOne(root, { srcDb, dstDb, accountId, guid: item.guid, name: item.name });
      done.push({ ...item, ...moved });
    }
  } catch (error) {
    for (const item of done) await rollbackMoved(root, dstDb, item).catch(() => {});
    throw error;
  }

  const meta = { createdAt: new Date().toISOString(), username: login, accountId, from: srcKey, to: dstKey, characters: picked, file: fileName };
  await fsp.writeFile(backupFile.replace(/\.sql$/, '.json'), JSON.stringify(meta, null, 2));
  notify(`转服完成：${picked.length} 个角色已到 ${REALMS[dstKey].title}。`);
  return { moved: picked.map(item => item.name), backup: { name: fileName, file: backupFile }, from: srcKey, to: dstKey };
}

// 搬运单个角色：算目标库 guid 水位 → 逐表 INSERT…SELECT → 删源行
// 拆成「规划」（只生成 SQL，不执行）与「执行」两段：规划段即 UI 的“预览”，也是零写入核验手段。
async function planMove(root, { srcDb, dstDb, accountId, guid }) {
  const charGuid = await nextFree(root, dstDb, 'characters', 'guid');
  const itemBase = await nextFree(root, dstDb, 'item_instance', 'guid');
  const mailBase = await nextFree(root, dstDb, 'mail', 'id');
  const petBase = await nextFree(root, dstDb, 'character_pet', 'id');
  const eqBase = await nextFree(root, dstDb, 'character_equipmentsets', 'setguid');

  const maps = await buildMaps(root, srcDb, guid, { itemBase, mailBase, petBase, eqBase });
  const ctx = { charGuid, accountId, maps, srcDb, dstDb, oldGuid: guid };
  const dstCols = await columnsOf(root, dstDb);
  const srcCols = await columnsOf(root, srcDb);

  const inserts = [];
  // ① 角色本体（新 guid + 账号 + deleteInfos* 置 NULL）
  const bodySql = buildInsertMapped(ctx, { table: 'characters', kind: 'char', guidCols: ['guid'] }, dstCols, srcCols);
  if (bodySql) inserts.push(bodySql);
  // ② 物品主表（owner_guid = 旧角色 guid → 新角色 guid；主键 guid 重映射）
  const itemSql = buildInsertItems(ctx, dstCols, srcCols);
  if (itemSql) inserts.push(itemSql);
  // ③ 其余全部个人表（含邮件主表 mail、宠物主表、套装、银行、COA 表）
  for (const rule of TRANSFER_TABLES) {
    if (rule.table === 'characters' || rule.table === ITEM_TABLE) continue;
    const sql = buildInsertMapped(ctx, rule, dstCols, srcCols);
    if (sql) inserts.push(sql);
  }

  // 源库清理（社交 / 公会表不在清单里，保持原样）
  const deletes = deleteStatements(srcDb, { guid, values: { item: [...maps.item.keys()], mail: [...maps.mail.keys()], pet: [...maps.pet.keys()] } });
  return { charGuid, maps, inserts, deletes };
}

// 执行单个角色的搬运（规划 → 逐条执行 → 删源行）
async function moveOne(root, params) {
  const plan = await planMove(root, params);
  for (const sql of plan.inserts) await exec(root, sql);
  await execChunks(root, plan.deletes);
  return { newGuid: plan.charGuid, maps: plan.maps };
}

// 零写入预览：返回将执行的语句与各表行数估计，UI 可用作“转服前确认”。
async function plan(root, { username, from, to, guids } = {}) {
  const login = String(username || '').trim().toUpperCase();
  const srcKey = String(from || '');
  const dstKey = String(to || '');
  if (!isRealmKey(srcKey) || !isRealmKey(dstKey)) throw new Error('国度不合法。');
  if (srcKey === dstKey) throw new Error('来源国度与目标国度不能相同。');
  const srcDb = charactersDb(srcKey);
  const dstDb = charactersDb(dstKey);
  const want = [...new Set((Array.isArray(guids) ? guids : []).map(Number).filter(Number.isFinite))];
  if (!want.length) throw new Error('请至少选择一个要转服的角色。');
  if (want.length > 10) throw new Error('一次最多转 10 个角色。');
  const [accRow] = await query(root, `SELECT id FROM acore_auth.account WHERE UPPER(username) = '${login}'`);
  const accountId = Number(String(accRow || '').trim());
  if (!accountId) throw new Error(`没有名为 ${login} 的账号。`);
  const [dstExists] = await query(root, `SELECT COUNT(*) FROM information_schema.SCHEMATA WHERE SCHEMA_NAME = '${dstDb}'`);
  if (!Number(String(dstExists || '0').trim())) throw new Error('目标国度还没建立：请先在「国度」页里把它打开。');
  const summary = [];
  for (const guid of want) {
    const [row] = await query(root, `SELECT name FROM ${srcDb}.characters WHERE guid = ${guid} AND account = ${accountId}`);
    const charName = String(row || '').trim();
    if (!charName) throw new Error(`角色 ${guid} 不属于账号 ${login}，或已不存在。`);
    const itemCount = await countRows(root, srcDb, 'item_instance', `owner_guid = ${guid}`);
    const mailCount = await countRows(root, srcDb, 'mail', `receiver = ${guid}`);
    const petCount = await countRows(root, srcDb, 'character_pet', `owner = ${guid}`);
    summary.push({ guid, name: charName, items: itemCount, mails: mailCount, pets: petCount });
  }
  return { account: login, from: srcKey, to: dstKey, characters: summary };
}

// 计算旧→新编号映射
async function buildMaps(root, db, guid, base) {
  const itemIds = await columnList(root, `SELECT guid FROM ${db}.item_instance WHERE owner_guid = ${guid} ORDER BY guid`);
  const mailIds = await columnList(root, `SELECT id FROM ${db}.mail WHERE receiver = ${guid} ORDER BY id`);
  const petIds = await columnList(root, `SELECT id FROM ${db}.character_pet WHERE owner = ${guid} ORDER BY id`);
  const setIds = await columnList(root, `SELECT setguid FROM ${db}.character_equipmentsets WHERE guid = ${guid} ORDER BY setguid`);
  const toMap = (list, start) => new Map(list.map((oldId, index) => [Number(oldId), start + index]));
  return { item: toMap(itemIds, base.itemBase), mail: toMap(mailIds, base.mailBase), pet: toMap(petIds, base.petBase), eqset: toMap(setIds, base.eqBase) };
}

// 物品主表（item_instance）：按主键 guid 取行；主键 guid 改成新物品编号。
// 🔴 核心把 owner_guid 标记为 GUID_TYPE_CHAR（PlayerDump.cpp:408），也就是物品的“主人”必须改成
//    【新角色 guid】——否则物品在目标国度会挂在一个不存在的角色身上（背包看不见、装备丢失）。
//    这里严格照核心：guid → 新物品编号，owner_guid → 新角色 guid，其余列原样。
// 返回待执行 SQL（不执行）；无物品时返回 ''。
function buildInsertItems(ctx, dstCols, srcCols) {
  const dst = dstCols.get(ITEM_TABLE);
  const src = srcCols.get(ITEM_TABLE);
  if (!dst || !src || !ctx.maps.item.size) return '';
  const columns = dst.filter(col => src.includes(col));
  if (!columns.length) return '';
  const select = columns.map(column => {
    const col = column.toLowerCase();
    if (col === 'guid') return caseMap(column, ctx.maps.item);          // 新物品编号
    if (col === 'owner_guid') return String(ctx.charGuid);              // 新角色 guid（核心 GUID_TYPE_CHAR）
    return `\`${column}\``;
  }).join(', ');
  const list = [...ctx.maps.item.keys()].join(',');
  return `SET @OLD_SQL_MODE=@@SQL_MODE; SET SQL_MODE='NO_AUTO_VALUE_ON_ZERO'; ` +
    `INSERT INTO \`${ctx.dstDb}\`.\`${ITEM_TABLE}\` (${columns.map(col => `\`${col}\``).join(', ')}) ` +
    `SELECT ${select} FROM \`${ctx.srcDb}\`.\`${ITEM_TABLE}\` WHERE guid IN (${list}); SET SQL_MODE=@OLD_SQL_MODE;`;
}

// 把一张表的源行按映射插到目标库（返回 SQL，不执行）
function buildInsertMapped(ctx, rule, dstCols, srcCols) {
  const dst = dstCols.get(rule.table);
  const src = srcCols.get(rule.table);
  if (!dst || !src) return '';
  const columns = dst.filter(col => src.includes(col));
  if (!columns.length) return '';
  const where = whereFor(rule, ctx);
  if (where === null) return '';
  const select = columns.map(column => mappedExpr(rule, column, ctx)).join(', ');
  return `SET @OLD_SQL_MODE=@@SQL_MODE; SET SQL_MODE='NO_AUTO_VALUE_ON_ZERO'; ` +
    `INSERT INTO \`${ctx.dstDb}\`.\`${rule.table}\` (${columns.map(col => `\`${col}\``).join(', ')}) ` +
    `SELECT ${select} FROM \`${ctx.srcDb}\`.\`${rule.table}\` WHERE ${where}; SET SQL_MODE=@OLD_SQL_MODE;`;
}

function mappedExpr(rule, column, ctx) {
  const col = column.toLowerCase();
  const table = rule.table;
  if (table === 'characters') {
    if (col === 'guid') return String(ctx.charGuid);
    if (col === 'account') return String(ctx.accountId);
    if (col === 'deleteinfos_account' || col === 'deleteinfos_name' || col === 'deletedate') return 'NULL';
    // 核心 LoadDump 会把 characters.online 强制置 0（PlayerDump.cpp:1111），避免“角色已在线”脏状态。
    if (col === 'online') return '0';
    return `\`${column}\``;
  }
  if (has(rule.guidCols, col)) return String(ctx.charGuid);
  if (has(rule.itemCols, col)) return caseMap(column, ctx.maps.item);
  if (has(rule.mailCols, col)) return caseMap(column, ctx.maps.mail);
  if (has(rule.petCols, col)) return caseMap(column, ctx.maps.pet);
  if (has(rule.eqsetCols, col)) return caseMap(column, ctx.maps.eqset);
  return `\`${column}\``;
}
const has = (list, col) => Array.isArray(list) && list.some(name => name.toLowerCase() === col);
function caseMap(column, map) {
  if (!map || !map.size) return `\`${column}\``;
  const whens = [...map.entries()].map(([oldId, newId]) => `WHEN ${oldId} THEN ${newId}`).join(' ');
  return `CASE \`${column}\` ${whens} ELSE \`${column}\` END`;
}

function whereFor(rule, ctx) {
  switch (rule.kind) {
    case 'char': return `guid = ${ctx.oldGuid}`;
    case 'owner': return `owner = ${ctx.oldGuid}`;
    case 'mail': return `receiver = ${ctx.oldGuid}`;
    case 'bank': return `owner_id = ${ctx.oldGuid} AND owner_kind = 0`;
    case 'item': {
      const list = [...ctx.maps.item.keys()].join(',');
      if (!list) return null;
      // 核心 DTT_ITEM_TABLE 若带角色列（RegisterItemTable 第三个参数），WHERE 还要 AND 角色列 = 角色
      // （PlayerDump.cpp:827-828）。只有 ascension_manastorm_cache / coa_character_looted_item 两表带；
      // character_gifts（DTT_ITEM_GIFT）不带，故用独立的 charFilter 标志，绝不误加。
      const extra = rule.charFilter ? ` AND \`${rule.charFilter}\` = ${ctx.oldGuid}` : '';
      return `\`${rule.itemWhere || 'item_guid'}\` IN (${list})${extra}`;
    }
    case 'mailitem': {
      const list = [...ctx.maps.mail.keys()].join(',');
      return list ? `mail_id IN (${list})` : null;
    }
    case 'pettable': {
      const list = [...ctx.maps.pet.keys()].join(',');
      return list ? `guid IN (${list})` : null;
    }
    default: return null;
  }
}

// ------------------------------------------------------------------
// 删除角色（源库清理 / 目标库回滚）：只删个人数据表，社交公会表一律不动
// ------------------------------------------------------------------
// 生成删除语句（不执行）。who = 要删除的角色 guid（源库=旧 guid，回滚=新 guid）
function deleteStatements(db, { guid, values }) {
  const itemIds = values?.item || [];
  const mailIds = values?.mail || [];
  const petIds = values?.pet || [];
  const stmts = [`DELETE FROM \`${db}\`.\`characters\` WHERE guid = ${guid}`];
  for (const rule of TRANSFER_TABLES) {
    if (rule.table === 'characters') continue;
    let where = null;
    if (rule.kind === 'char') where = `guid = ${guid}`;
    else if (rule.kind === 'owner') where = `owner = ${guid}`;
    else if (rule.kind === 'mail') where = `receiver = ${guid}`;
    else if (rule.kind === 'bank') where = `owner_id = ${guid} AND owner_kind = 0`;
    else if (rule.kind === 'item') where = itemIds.length ? `\`${rule.itemWhere || 'item_guid'}\` IN (${itemIds.join(',')})${rule.charFilter ? ` AND \`${rule.charFilter}\` = ${guid}` : ''}` : null;
    else if (rule.kind === 'mailitem') where = mailIds.length ? `mail_id IN (${mailIds.join(',')})` : null;
    else if (rule.kind === 'pettable') where = petIds.length ? `guid IN (${petIds.join(',')})` : null;
    if (!where) continue;
    stmts.push(`DELETE FROM \`${db}\`.\`${rule.table}\` WHERE ${where}`);
  }
  if (itemIds.length) stmts.push(`DELETE FROM \`${db}\`.\`${ITEM_TABLE}\` WHERE guid IN (${itemIds.join(',')})`);
  return stmts;
}

// 批量执行语句（每条 40 个一批，避免单条过长）
async function execChunks(root, stmts) {
  for (let i = 0; i < stmts.length; i += 40) await exec(root, stmts.slice(i, i + 40).join('; '));
}

// 源库清理：按【旧】guid / 旧编号
const deleteCharacterRows = (root, db, { guid, maps }) =>
  execChunks(root, deleteStatements(db, { guid, values: { item: [...(maps?.item?.keys?.() || [])], mail: [...(maps?.mail?.keys?.() || [])], pet: [...(maps?.pet?.keys?.() || [])] } }));

// 出错回滚：新角色用新 guid（= charGuid），按【新】guid / 新编号删掉已写入的行
async function rollbackMoved(root, dstDb, { newGuid, maps }) {
  const stmts = deleteStatements(dstDb, {
    guid: newGuid,
    values: { item: [...(maps?.item?.values?.() || [])], mail: [...(maps?.mail?.values?.() || [])], pet: [...(maps?.pet?.values?.() || [])] },
  });
  await execChunks(root, stmts);
}

// ------------------------------------------------------------------
// 备份：逐表 dump 成 .sql（可在 UI 恢复）
// ------------------------------------------------------------------
async function backupCharacters(root, { db, accountId, chars, file }) {
  const { dump, args } = connectInfo(root);
  const out = [];
  out.push(`-- By leewheel 20261207 角色转服备份（源库 ${db}，账号 ${accountId}）\n`);
  out.push('SET FOREIGN_KEY_CHECKS=0;\n');
  const dumpTable = (table, where) => run(dump, [...args, '--no-create-info', '--skip-add-locks', '--complete-insert', '--skip-comments', '--default-character-set=utf8mb4', '--where', where, db, table]).catch(() => '');
  for (const { guid, name } of chars) {
    out.push(`\n-- 角色 ${guid}（${name}）\n`);
    const itemIds = await columnList(root, `SELECT guid FROM ${db}.item_instance WHERE owner_guid = ${guid}`);
    const mailIds = await columnList(root, `SELECT id FROM ${db}.mail WHERE receiver = ${guid}`);
    const petIds = await columnList(root, `SELECT id FROM ${db}.character_pet WHERE owner = ${guid}`);
    out.push(await dumpTable('characters', `guid = ${guid}`));
    if (itemIds.length) out.push(await dumpTable(ITEM_TABLE, `guid IN (${itemIds.join(',')})`));
    if (mailIds.length) out.push(await dumpTable('mail', `id IN (${mailIds.join(',')})`));
    if (petIds.length) out.push(await dumpTable('character_pet', `id IN (${petIds.join(',')})`));
    for (const rule of TRANSFER_TABLES) {
      if (rule.table === 'characters') continue;
      const where = backupWhere(rule, guid, itemIds, mailIds, petIds);
      if (!where) continue;
      out.push(await dumpTable(rule.table, where));
    }
  }
  out.push('SET FOREIGN_KEY_CHECKS=1;\n');
  await fsp.writeFile(file, out.join(''));
  return file;
}

function backupWhere(rule, guid, itemIds, mailIds, petIds) {
  switch (rule.kind) {
    case 'char': return `guid = ${guid}`;
    case 'owner': return `owner = ${guid}`;
    case 'mail': return `receiver = ${guid}`;
    case 'bank': return `owner_id = ${guid} AND owner_kind = 0`;
    case 'item': return itemIds.length ? `\`${rule.itemWhere || 'item_guid'}\` IN (${itemIds.join(',')})${rule.charFilter ? ` AND \`${rule.charFilter}\` = ${guid}` : ''}` : null;
    case 'mailitem': return mailIds.length ? `mail_id IN (${mailIds.join(',')})` : null;
    case 'pettable': return petIds.length ? `guid IN (${petIds.join(',')})` : null;
    default: return null;
  }
}

// ------------------------------------------------------------------
// 恢复：把备份 .sql 导回源库（角色回到原国度）
// ------------------------------------------------------------------
async function restore(root, file, { notify = () => {} } = {}) {
  const target = path.resolve(String(file || ''));
  if (!fs.existsSync(target) || !/\.sql$/.test(target)) throw new Error('找不到这份转服备份。');
  notify('正在把角色导回原国度…');
  const { mysql, args } = connectInfo(root);
  await new Promise((resolve, reject) => {
    const child = spawn(mysql, [...args, '--default-character-set=utf8mb4'], { windowsHide: true, stdio: ['pipe', 'ignore', 'pipe'] });
    let err = '';
    child.stderr.on('data', chunk => { err += chunk.toString('utf8'); });
    const timer = setTimeout(() => { try { child.kill(); } catch {} reject(new Error('恢复超时。')); }, 600000);
    child.once('error', error => { clearTimeout(timer); reject(error); });
    child.once('exit', code => {
      clearTimeout(timer);
      code === 0 ? resolve() : reject(new Error(err.trim().split(/\r?\n/).filter(Boolean).pop() || `恢复失败（退出码 ${code}）`));
    });
    const stream = fs.createReadStream(target);
    stream.on('error', reject);
    stream.pipe(child.stdin);
    stream.on('end', () => child.stdin.end());
  });
  notify('恢复完成：角色已回到原国度。');
  return { restored: path.basename(target) };
}

async function listTransfers(root) {
  const names = await fsp.readdir(BACKUP_DIR(root)).catch(() => []);
  const list = [];
  for (const name of names.filter(item => /^transfer-.*\.sql$/.test(item)).sort().reverse()) {
    const file = path.join(BACKUP_DIR(root), name);
    const stat = await fsp.stat(file).catch(() => null);
    if (!stat) continue;
    let meta = {};
    try { meta = JSON.parse(await fsp.readFile(file.replace(/\.sql$/, '.json'), 'utf8')); } catch {}
    list.push({ name, file, size: stat.size, createdAt: meta.createdAt || stat.mtime.toISOString(), from: meta.from || '', to: meta.to || '', username: meta.username || '', characters: meta.characters || [] });
  }
  return list;
}

// ------------------------------------------------------------------
// 小工具
// ------------------------------------------------------------------
async function nextFree(root, db, table, column) {
  const [row] = await query(root, `SELECT IFNULL(MAX(\`${column}\`), 0) + 1 FROM \`${db}\`.\`${table}\``);
  return Number(String(row || '1').trim()) || 1;
}
async function columnsOf(root, db) {
  const rows = await query(root, `SELECT TABLE_NAME, COLUMN_NAME FROM information_schema.COLUMNS WHERE TABLE_SCHEMA='${db}' ORDER BY ORDINAL_POSITION`);
  const map = new Map();
  for (const line of rows.filter(Boolean)) {
    const [table, column] = line.split('\t');
    if (!map.has(table)) map.set(table, []);
    map.get(table).push(column);
  }
  return map;
}
async function countRows(root, db, table, where) {
  const [row] = await query(root, `SELECT COUNT(*) FROM \`${db}\`.\`${table}\` WHERE ${where}`);
  return Number(String(row || '0').trim()) || 0;
}
const pad = value => String(value).padStart(2, '0');
function dateStamp(date = new Date()) { return `${date.getFullYear()}${pad(date.getMonth() + 1)}${pad(date.getDate())}-${pad(date.getHours())}${pad(date.getMinutes())}${pad(date.getSeconds())}`; }

module.exports = { REALMS, REALM_KEYS, isRealmKey, charactersDb, listAccountCharacters, plan, transfer, restore, listTransfers, BACKUP_DIR };
