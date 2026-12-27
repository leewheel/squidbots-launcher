'use strict';
//By leewheel 2026年12月7日 角色转服（Realm transfer）界面。
//
// 用处：把某个账号在【一个国度】上的角色，搬到【另一个国度】上去。
//   · 填入账号名 →「列出所有角色」→ 按国度分开显示该账号的全部角色；
//   · 勾选【同一个国度】里的若干角色（可多选）→ 选一个【不同的国度】→「转服」；
//   · 转服前自动把源角色备份一份（存 Backups\transfers\），转服 UI 上可以一键恢复。
// 铁律（老大 2026-12-07 明确要求）：
//   只转【属于角色个人】的数据——角色本体、金币、装备、背包/银行/仓库物品、完成的任务、
//   获得的成就、天赋、技能、声望、宠物、邮件、COA 各系统进度；
//   **绝不转移公会、好友/屏蔽、组队、私人频道、竞技场队伍等任何社交关系**。
//   执行时要求源国度与目标国度都已停止服务（世界服正加载角色时改库会把数据弄坏）。

const TRANSFER_REALMS = [
  { key: 'coa', title: 'Conquest of Azeroth' },
  { key: 'wildcard', title: 'Darkmoon (Wildcard)' },
  { key: 'reborn', title: 'WCR' },
  { key: 'dawnrise', title: 'Dawnrise (Free Pick)' },
  { key: 'living', title: 'Malfurion' },
];
const transferRealmTitle = key => TRANSFER_REALMS.find(item => item.key === key)?.title || key;

// 转服弹窗的界面状态（每次动作后重画）
const transferState = {
  account: '',
  listed: null,        // transferRealmList 的结果
  picked: new Set(),   // 勾选的角色 guid
  from: '',            // 勾选角色所属的国度（勾选后自动确定）
  to: '',              // 目标国度
  busy: false,
  line: '',            // 进度行
  step: 'form',        // form（填账号）| pick（挑角色）| done（完成）
  result: null,
  backups: [],
  showBackups: false,
};

function transferReset() {
  transferState.account = '';
  transferState.listed = null;
  transferState.picked = new Set();
  transferState.from = '';
  transferState.to = '';
  transferState.busy = false;
  transferState.line = '';
  transferState.step = 'form';
  transferState.result = null;
  transferState.showBackups = false;
}

// 角色行：勾选框 + 名字 + 等级 + 金币
function transferCharRow(realmKey, item) {
  const on = transferState.picked.has(item.guid);
  const gold = (Number(item.money) || 0) / 10000;
  return `<label class="transfer-char${on ? ' on' : ''}">
    <input type="checkbox" data-action="transfer-pick" data-guid="${item.guid}" data-realm="${esc(realmKey)}" ${on ? 'checked' : ''}>
    <span class="transfer-char-name">${esc(item.name)}</span>
    <span class="transfer-char-meta">${esc(t('transfer.level', '等级 {n}', { n: item.level }))} · ${gold.toFixed(2)} ${esc(t('transfer.gold', '金币'))}</span>
  </label>`;
}

// 按国度分组显示角色
function transferRealmGroups() {
  const realms = transferState.listed?.realms || [];
  const withChars = realms.filter(realm => realm.available !== false && (realm.characters || []).length);
  if (!withChars.length) {
    return `<p class="muted small">${esc(t('transfer.none', '这个账号在任何一个国度都还没有角色。'))}</p>`;
  }
  return withChars.map(realm => `<section class="transfer-group">
    <header>${icon('globe')}<strong>${esc(transferRealmTitle(realm.key))}</strong><small>${esc(t('transfer.count', '{n} 个角色', { n: realm.characters.length }))}</small></header>
    ${realm.characters.map(item => transferCharRow(realm.key, item)).join('')}
  </section>`).join('');
}

// 目标国度下拉（排除来源国度）。选中项与 state 保持同步：state.to 为空或落在来源国度上时，
// 自动落到第一个可用国度，避免"下拉显示 A、状态却是空"的不一致。
function transferTargetOptions() {
  const from = transferState.from;
  const usable = TRANSFER_REALMS.filter(realm => realm.key !== from);
  if (!usable.length) return '';
  if (!transferState.to || transferState.to === from) transferState.to = usable[0].key;
  return usable.map(realm => `<option value="${esc(realm.key)}" ${transferState.to === realm.key ? 'selected' : ''}>${esc(transferRealmTitle(realm.key))}</option>`).join('');
}

function transferBackupsBlock() {
  const list = transferState.backups || [];
  if (!list.length) return `<p class="muted small">${esc(t('transfer.noBackup', '还没有转服备份。转服时会给源角色自动备份一份，随时可以恢复。'))}</p>`;
  return `<ul class="plain-list">${list.slice(0, 12).map(item => {
    const names = (item.characters || []).map(ch => ch.name).join('、');
    const when = String(item.createdAt || '').replace('T', ' ').slice(0, 16);
    return `<li class="transfer-backup">
      <div><strong>${esc(names || t('transfer.someChars', '若干角色'))}</strong>
      <small class="muted">${esc(transferRealmTitle(item.from))} → ${esc(transferRealmTitle(item.to))} · ${esc(when)}</small></div>
      <button class="button ghost small" data-action="transfer-restore" data-file="${esc(item.file)}" ${transferState.busy ? 'disabled' : ''}>${icon('download')}${esc(t('transfer.restoreBtn', '恢复'))}</button>
    </li>`;
  }).join('')}</ul>`;
}

function transferRender() {
  const s = transferState;
  let content;

  if (s.step === 'form') {
    content = `<div class="dialog-content">
      <p class="muted small">${esc(t('transfer.intro', '把某个账号的角色，从一个国度搬到另一个国度。只转角色个人数据（金币、装备、背包与仓库物品、任务、成就、天赋、技能、宠物、邮件等），公会与好友等社交关系不会转移。'))}</p>
      <label class="chars-label">${esc(t('transfer.account', '游戏账号'))}</label>
      <div class="button-row"><input class="text-input" id="transfer-account" maxlength="20" autocomplete="off" spellcheck="false" value="${esc(s.account)}" placeholder="${esc(t('transfer.accountHint', '账号名（登录游戏用的那个）'))}">
        <button class="button primary small" data-action="transfer-list" ${s.busy ? 'disabled' : ''}>${icon('search')}${esc(t('transfer.listBtn', '列出所有角色'))}</button></div>
      ${s.line ? `<p class="transfer-line">${esc(s.line)}</p>` : ''}
    </div>`;
  } else if (s.step === 'pick') {
    const count = s.picked.size;
    content = `<div class="dialog-content">
      <p class="muted small">${esc(t('transfer.pickHint', '勾选要转服的角色（只能选【同一个国度】的角色），再选一个【不同的国度】作为目标。'))}</p>
      ${transferRealmGroups()}
      <div class="transfer-target">
        <label class="chars-label">${esc(t('transfer.target', '目标国度'))}</label>
        <select class="text-input" id="transfer-target" data-action="transfer-target" ${count ? '' : 'disabled'}>${transferTargetOptions()}</select>
      </div>
      ${s.from ? `<p class="muted small">${esc(t('transfer.summary', '已选 {n} 个角色，来自 {from}，将转到 {to}。', { n: count, from: transferRealmTitle(s.from), to: s.to ? transferRealmTitle(s.to) : t('transfer.chooseTo', '（请选目标国度）') }))}</p>` : `<p class="muted small">${esc(t('transfer.pickNone', '请先勾选角色。'))}</p>`}
      <p class="muted small">⚠ ${esc(t('transfer.offHint', '转服要求源国度与目标国度都已停止服务，请先在「国度」页把它们停掉。'))}</p>
      <div class="button-row"><button class="button ghost small" data-action="transfer-back">${icon('arrow')}${esc(t('transfer.back', '换账号'))}</button>
        <button class="button ghost small" data-action="transfer-toggleBackups">${icon('database')}${esc(t('transfer.showBackups', '查看恢复备份'))}</button></div>
      ${s.showBackups ? `<section class="transfer-group"><header>${icon('database')}<strong>${esc(t('transfer.backups', '转服备份'))}</strong></header>${transferBackupsBlock()}</section>` : ''}
      ${s.line ? `<p class="transfer-line">${esc(s.line)}</p>` : ''}
    </div>
    <footer class="dialog-foot"><button class="button ghost" data-action="dialog-close">${esc(t('common.close', '关闭'))}</button>
      <button class="button primary" data-action="transfer-run" ${count && s.to && !s.busy ? '' : 'disabled'}>${icon('swords')}${esc(t('transfer.run', '转服'))}</button></footer>`;
  } else {
    const moved = (s.result?.moved || []).join('、');
    content = `<div class="dialog-content">
      <p class="transfer-done">${icon('check')}${esc(t('transfer.done', '转服完成：{chars} 已转到 {to}。', { chars: moved, to: transferRealmTitle(s.result?.to) }))}</p>
      <p class="muted small">${esc(t('transfer.doneHint', '源角色已备份，可在「查看恢复备份」里恢复到原国度。启动原国度与目标国度即可看到角色。'))}</p>
      <section class="transfer-group"><header>${icon('database')}<strong>${esc(t('transfer.backups', '转服备份'))}</strong></header>${transferBackupsBlock()}</section>
    </div>
    <footer class="dialog-foot"><button class="button ghost" data-action="transfer-another">${esc(t('transfer.another', '再转一个账号'))}</button>
      <button class="button primary" data-action="dialog-close">${esc(t('common.close', '关闭'))}</button></footer>`;
  }

  return `${dialog.header(t('transfer.title', '角色转服'), t('transfer.subtitle', '把角色从一个国度搬到另一个国度（不转公会等社交关系）'))}${content}`;
}

function transferRepaint() {
  dialog.open(transferRender());
}

async function transferDialog() {
  transferReset();
  // 先尝试读备份列表（读不到不影响填账号）
  transferState.backups = (await App.api.transferList().catch(() => ({ backups: [] }))).backups || [];
  transferRepaint();
}

async function transferList() {
  const account = ($('#transfer-account')?.value || '').trim();
  if (!account) { toast(t('transfer.needAccount', '请先填写游戏账号。'), 'error'); return; }
  transferState.account = account;
  transferState.line = t('transfer.listing', '正在列出该账号的角色…');
  transferRepaint();
  try {
    const listed = await App.api.transferRealmList(account);
    transferState.listed = listed;
    transferState.picked = new Set();
    transferState.from = '';
    transferState.to = '';
    transferState.line = '';
    transferState.step = 'pick';
    transferRepaint();
  } catch (error) {
    transferState.line = '';
    transferRepaint();
    throw error;
  }
}

async function transferRun() {
  const s = transferState;
  if (!s.picked.size) return;
  if (!s.to) { toast(t('transfer.needTarget', '请先选择目标国度。'), 'error'); return; }
  const names = [];
  for (const realm of s.listed?.realms || []) for (const item of realm.characters || []) if (s.picked.has(item.guid)) names.push(item.name);
  const ok = await confirmDialog({
    title: t('transfer.confirmTitle', '确定转服？'),
    body: esc(t('transfer.confirmBody', '将把 {chars} 从 {from} 转到 {to}。转服前会自动备份源角色；转服只搬角色个人数据，不搬公会等社交关系。请确认这两个国度都已停止服务。', { chars: names.join('、'), from: transferRealmTitle(s.from), to: transferRealmTitle(s.to) })),
    confirm: t('transfer.run', '转服'),
  });
  if (!ok) return;
  s.busy = true;
  s.line = t('transfer.working', '正在转服，请保持启动器开着…');
  transferRepaint();
  const off = App.api.onTransferProgress?.(line => { transferState.line = line; transferRepaint(); });
  try {
    const result = await App.api.transferRun({ username: s.account, from: s.from, to: s.to, guids: [...s.picked] });
    transferState.result = result;
    transferState.backups = (await App.api.transferList().catch(() => ({ backups: s.backups }))).backups || s.backups;
    transferState.step = 'done';
    toast(t('transfer.done', '转服完成：{chars} 已转到 {to}。', { chars: (result.moved || []).join('、'), to: transferRealmTitle(result.to) }), 'success');
  } finally {
    off?.();
    transferState.busy = false;
    transferState.line = '';
    transferRepaint();
  }
}

async function transferRestore(file) {
  const item = (transferState.backups || []).find(entry => entry.file === file);
  const names = (item?.characters || []).map(ch => ch.name).join('、') || t('transfer.someChars', '若干角色');
  const ok = await confirmDialog({
    title: t('transfer.restoreTitle', '恢复这份备份？'),
    body: esc(t('transfer.restoreBody', '将把 {chars} 导回原国度（{from}）。若同名的角色还在，请不要恢复。请确认原国度已停止服务。', { chars: names, from: transferRealmTitle(item?.from) })),
    confirm: t('transfer.restoreBtn', '恢复'),
    danger: true,
  });
  if (!ok) return;
  transferState.busy = true;
  transferState.line = t('transfer.restoring', '正在恢复角色…');
  transferRepaint();
  const off = App.api.onTransferProgress?.(line => { transferState.line = line; transferRepaint(); });
  try {
    const result = await App.api.transferRestore(file);
    toast(t('transfer.restored', '已恢复：{file}', { file: result.restored }), 'success');
  } finally {
    off?.();
    transferState.busy = false;
    transferState.line = '';
    transferRepaint();
  }
}

Object.assign(App.actions, {
  'transfer-dialog': button => guard(async () => { await transferDialog(); }, button),
  'transfer-list': button => guard(() => transferList(), button),
  'transfer-back': () => guard(async () => { transferState.step = 'form'; transferState.line = ''; transferRepaint(); }),
  'transfer-another': () => guard(async () => { transferReset(); transferState.backups = (await App.api.transferList().catch(() => ({ backups: [] }))).backups || []; transferRepaint(); }),
  'transfer-toggleBackups': () => guard(async () => {
    transferState.showBackups = !transferState.showBackups;
    if (transferState.showBackups) transferState.backups = (await App.api.transferList().catch(() => ({ backups: [] }))).backups || [];
    transferRepaint();
  }),
  'transfer-run': button => guard(() => transferRun(), button),
  'transfer-restore': button => guard(() => transferRestore(button.dataset.file), button),
});

// 勾选角色 / 选择目标国度走的是 change 事件（不是 click）：框架的全局 click 处理器抓不到 select 的 change，
// 所以在这里自己委托一次。勾选角色只能来自同一个国度（否则拒绝）；选了来源国度后目标国度自动排除来源。
document.addEventListener('change', event => {
  const target = event.target?.closest?.('[data-action]');
  if (!target) return;
  if (target.dataset.action === 'transfer-pick') {
    const guid = Number(target.dataset.guid);
    const realm = target.dataset.realm;
    if (target.checked) {
      if (transferState.from && transferState.from !== realm) {
        target.checked = false;
        toast(t('transfer.oneRealm', '一次只能转同一个国度的角色：请先取消已选的角色。'), 'error');
        return;
      }
      transferState.from = realm;
      transferState.picked.add(guid);
    } else {
      transferState.picked.delete(guid);
      if (!transferState.picked.size) { transferState.from = ''; transferState.to = ''; }
    }
    if (transferState.to === transferState.from) transferState.to = '';
    transferRepaint();
  } else if (target.dataset.action === 'transfer-target') {
    transferState.to = target.value;
    transferRepaint();
  }
});

