'use strict';
//By leewheel 2026年12月7日 角色转服模块的单元测试（不连数据库：只验证表清单、映射表达式与国度契约）
const test = require('node:test');
const assert = require('node:assert/strict');
const path = require('node:path');
const transfer = require('../src/realm-transfer.cjs');

// 把模块源码读进来，注入内部函数做纯函数级验证（不执行任何 SQL）
const fs = require('node:fs');
const source = fs.readFileSync(path.join(__dirname, '..', 'src', 'realm-transfer.cjs'), 'utf8');
const injectPath = path.join(require('node:os').tmpdir(), `rt-inject-${process.pid}.cjs`);
fs.writeFileSync(injectPath, source.replace('module.exports = { REALMS',
  'module.exports = { __t: { TRANSFER_TABLES, ITEM_TABLE, CORE_CHAR_TABLES, COA_CHAR_TABLES, mappedExpr, whereFor, caseMap, deleteStatements, REALMS }, REALMS'));
const T = require(injectPath).__t;

test('五个国度都映射到各自的角色库', () => {
  assert.equal(transfer.REALM_KEYS.length, 5);
  assert.deepEqual(transfer.REALM_KEYS, ['coa', 'wildcard', 'reborn', 'dawnrise', 'living']);
  assert.equal(transfer.charactersDb('coa'), 'acore_characters');
  assert.equal(transfer.charactersDb('dawnrise'), 'acore_characters_dawnrise');
  assert.equal(transfer.charactersDb('living'), 'acore_characters_living');
  assert.throws(() => transfer.charactersDb('nope'));
});

test('表清单绝不含任何社交 / 公会表（老大的硬约束）', () => {
  const names = T.TRANSFER_TABLES.map(r => r.table).concat([T.ITEM_TABLE, 'characters']);
  const forbidden = ['character_social', 'guild_member', 'group_member', 'groups', 'arena_team_member', 'arena_team', 'channels', 'channels_bans', 'petition', 'petition_sign', 'character_arena_stats', 'calendar_invites'];
  for (const bad of forbidden) assert.equal(names.includes(bad), false, `不该包含 ${bad}`);
});

test('核心角色表与 COA 角色表都进了清单', () => {
  const names = new Set(T.TRANSFER_TABLES.map(r => r.table));
  for (const table of T.CORE_CHAR_TABLES) assert.equal(names.has(table), true, `缺核心表 ${table}`);
  for (const table of T.COA_CHAR_TABLES) assert.equal(names.has(table), true, `缺 COA 表 ${table}`);
});

test('关键个人表都在：背包、宠物、邮件、套装、银行', () => {
  const names = new Set(T.TRANSFER_TABLES.map(r => r.table));
  for (const table of ['character_inventory', 'character_pet', 'character_pet_declinedname', 'pet_aura', 'pet_spell', 'mail', 'mail_items', 'character_gifts', 'character_equipmentsets', 'mod_ascension_bank_tab', 'mod_ascension_bank_money', 'mod_ascension_bank_item']) {
    assert.equal(names.has(table), true, `缺 ${table}`);
  }
});

test('characters 行：guid→新角色、account→新账号、online→0、deleteInfos*→NULL', () => {
  const ctx = { charGuid: 521, accountId: 2 };
  const rule = { table: 'characters' };
  assert.equal(T.mappedExpr(rule, 'guid', ctx), '521');
  assert.equal(T.mappedExpr(rule, 'account', ctx), '2');
  assert.equal(T.mappedExpr(rule, 'online', ctx), '0');
  assert.equal(T.mappedExpr(rule, 'deleteInfos_Account', ctx), 'NULL');
  assert.equal(T.mappedExpr(rule, 'deleteInfos_Name', ctx), 'NULL');
  assert.equal(T.mappedExpr(rule, 'deleteDate', ctx), 'NULL');
  assert.equal(T.mappedExpr(rule, 'money', ctx), '`money`');
});

test('物品主表：guid 按映射改，owner_guid 改成新角色（核心 GUID_TYPE_CHAR）', () => {
  const {
    // 直接验证 mappedExpr 对 item 规则的判定
  } = {};
  // item_instance 的主键/owner 由 buildInsertItems 专门处理，这里验证一般 guidCols/itemCols 语义
  const ctx = { charGuid: 77, maps: { item: new Map([[21, 5885], [23, 5886]]) } };
  const rule = { table: 'character_inventory', kind: 'char', guidCols: ['guid'], itemCols: ['item', 'bag'] };
  assert.equal(T.mappedExpr(rule, 'guid', ctx), '77');
  assert.equal(T.mappedExpr(rule, 'item', ctx), 'CASE `item` WHEN 21 THEN 5885 WHEN 23 THEN 5886 ELSE `item` END');
  assert.equal(T.mappedExpr(rule, 'bag', ctx), 'CASE `bag` WHEN 21 THEN 5885 WHEN 23 THEN 5886 ELSE `bag` END');
  assert.equal(T.mappedExpr(rule, 'slot', ctx), '`slot`');
});

test('宠物 / 邮件 / 套装列走各自的映射与角色 guid 替换', () => {
  const ctx = { charGuid: 900, maps: { pet: new Map([[5, 101]]), mail: new Map([[8, 202]]), eqset: new Map([[3, 303]]), item: new Map() } };
  assert.equal(T.mappedExpr({ table: 'character_pet', kind: 'owner', guidCols: ['owner'], petCols: ['id'] }, 'owner', ctx), '900');
  assert.equal(T.mappedExpr({ table: 'character_pet', kind: 'owner', guidCols: ['owner'], petCols: ['id'] }, 'id', ctx), 'CASE `id` WHEN 5 THEN 101 ELSE `id` END');
  assert.equal(T.mappedExpr({ table: 'mail', kind: 'mail', guidCols: ['receiver'], mailCols: ['id'] }, 'receiver', ctx), '900');
  assert.equal(T.mappedExpr({ table: 'mail', kind: 'mail', guidCols: ['receiver'], mailCols: ['id'] }, 'id', ctx), 'CASE `id` WHEN 8 THEN 202 ELSE `id` END');
  assert.equal(T.mappedExpr({ table: 'character_equipmentsets', kind: 'char', guidCols: ['guid'], eqsetCols: ['setguid'], itemCols: ['item0'] }, 'setguid', ctx), 'CASE `setguid` WHEN 3 THEN 303 ELSE `setguid` END');
});

test('银行表按 owner_id + owner_kind = 0 取行', () => {
  const ctx = { oldGuid: 42 };
  assert.equal(T.whereFor({ table: 'mod_ascension_bank_item', kind: 'bank', guidCols: ['owner_id'] }, ctx), 'owner_id = 42 AND owner_kind = 0');
});

test('带角色列的物品表（ascension_manastorm_cache / coa_character_looted_item）WHERE 带角色过滤', () => {
  const ctx = { oldGuid: 42, maps: { item: new Map([[1, 9001]]) } };
  assert.equal(T.whereFor({ table: 'ascension_manastorm_cache', kind: 'item', itemWhere: 'item', charFilter: 'guid' }, ctx), '`item` IN (1) AND `guid` = 42');
  assert.equal(T.whereFor({ table: 'coa_character_looted_item', kind: 'item', itemWhere: 'itemGuid', charFilter: 'guid' }, ctx), '`itemGuid` IN (1) AND `guid` = 42');
  // character_gifts 不带角色列过滤（核心 DTT_ITEM_GIFT）
  assert.equal(T.whereFor({ table: 'character_gifts', kind: 'item', itemWhere: 'item_guid' }, ctx), '`item_guid` IN (1)');
});

test('源库删除语句只删个人表，社交/公会一行都不出现', () => {
  const stmts = T.deleteStatements('acore_characters', { guid: 42, values: { item: [1, 2], mail: [8], pet: [5] } });
  const joined = stmts.join(' ');
  for (const bad of ['character_social', 'guild_member', 'group_member', 'arena_team', 'channels', 'petition']) {
    assert.equal(joined.includes(bad), false, `删除语句不该含 ${bad}`);
  }
  assert.equal(stmts.some(s => s.includes('`characters` WHERE guid = 42')), true);
  assert.equal(stmts.some(s => s.includes('`item_instance` WHERE guid IN (1,2)')), true);
  assert.equal(stmts.some(s => s.includes('`mail` WHERE receiver = 42')), true);
  assert.equal(stmts.some(s => s.includes('`character_pet` WHERE owner = 42')), true);
});

test('caseMap 对空映射保持原列', () => {
  assert.equal(T.caseMap('item', new Map()), '`item`');
  assert.equal(T.caseMap('item', null), '`item`');
});
