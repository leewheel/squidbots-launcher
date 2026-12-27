'use strict';
// The Realms tab: one server, several ways to play. The CoA realm is the repack's own; Wildcard and Warcraft Reborn
// are extra realms with their own characters, bots and settings (accounts are shared). Each realm has its emblem
// and its colour, used everywhere a page works on one realm (settings, console) so nobody wonders where they are.

// Emblems drawn for this launcher (simple shapes, no image of another launcher or game).
const REALM_EMBLEMS = {
  coa: `<svg viewBox="0 0 64 64" aria-hidden="true"><defs><linearGradient id="re-coa" x1="0" y1="0" x2="0" y2="1"><stop offset="0" stop-color="#ffe7ad"/><stop offset="1" stop-color="#c7862c"/></linearGradient></defs>
    <path d="M32 4 54 12v18c0 15-10 25-22 30C20 55 10 45 10 30V12Z" fill="#1d1508" stroke="url(#re-coa)" stroke-width="3" stroke-linejoin="round"/>
    <path d="M20 44 44 20M44 44 20 20" stroke="url(#re-coa)" stroke-width="2.6" stroke-linecap="round" opacity=".55"/>
    <path d="M17 41l6 6M41 17l6 6M47 41l-6 6M23 17l-6 6" stroke="url(#re-coa)" stroke-width="2.4" stroke-linecap="round" opacity=".55"/>
    <path d="M32 15l3.6 12.4L48 31l-12.4 3.6L32 47l-3.6-12.4L16 31l12.4-3.6Z" fill="url(#re-coa)"/>
    <circle cx="32" cy="31" r="3.2" fill="#1d1508"/></svg>`,
  wildcard: `<svg viewBox="0 0 64 64" aria-hidden="true"><defs><linearGradient id="re-wc" x1="0" y1="0" x2="1" y2="1"><stop offset="0" stop-color="#f3b8ff"/><stop offset="1" stop-color="#8b43e6"/></linearGradient></defs>
    <g transform="rotate(16 44 22)"><rect x="32" y="8" width="25" height="25" rx="6" fill="#241238" stroke="url(#re-wc)" stroke-width="2.6"/>
      <circle cx="38.5" cy="14.5" r="2.4" fill="#f3c9ff"/><circle cx="50.5" cy="14.5" r="2.4" fill="#f3c9ff"/><circle cx="38.5" cy="26.5" r="2.4" fill="#f3c9ff"/><circle cx="50.5" cy="26.5" r="2.4" fill="#f3c9ff"/></g>
    <g transform="rotate(-14 25 38)"><rect x="8" y="21" width="33" height="33" rx="8" fill="url(#re-wc)"/>
      <circle cx="16" cy="29" r="3" fill="#fff"/><circle cx="24.5" cy="37.5" r="3" fill="#fff"/><circle cx="33" cy="46" r="3" fill="#fff"/><circle cx="33" cy="29" r="3" fill="#fff"/><circle cx="16" cy="46" r="3" fill="#fff"/></g></svg>`,
  reborn: `<svg viewBox="0 0 64 64" aria-hidden="true"><defs><linearGradient id="re-wr" x1="0" y1="1" x2="0" y2="0"><stop offset="0" stop-color="#b8541c"/><stop offset=".6" stop-color="#ff9a3c"/><stop offset="1" stop-color="#ffe2a0"/></linearGradient></defs>
    <path d="M29 36C21 36 11 30 5 17c8 4 14 5 19 3-3 5-2 10 5 13Z" fill="url(#re-wr)" opacity=".85"/>
    <path d="M35 36c8 0 18-6 24-19-8 4-14 5-19 3 3 5 2 10-5 13Z" fill="url(#re-wr)" opacity=".85"/>
    <path d="M32 7c6 9 11 15 8 26-1 6-5 10-8 23-3-13-7-17-8-23-3-11 2-17 8-26Z" fill="url(#re-wr)"/>
    <path d="M32 21c2.5 4 4 7 2.8 11.5-.6 2.4-1.8 4-2.8 7.5-1-3.5-2.2-5.1-2.8-7.5C28 28 29.5 25 32 21Z" fill="#fff3d6"/>
    <path d="M18 58h28" stroke="url(#re-wr)" stroke-width="2.6" stroke-linecap="round" opacity=".6"/></svg>`,
  dawnrise: `<svg viewBox="0 0 64 64" aria-hidden="true"><defs><linearGradient id="re-fp" x1="0" y1="1" x2="0" y2="0"><stop offset="0" stop-color="#2e9bd6"/><stop offset="1" stop-color="#ffe38a"/></linearGradient></defs>
    <path d="M14 42a18 18 0 0 1 36 0Z" fill="url(#re-fp)"/>
    <path d="M32 10v8M15 17l5 5.5M49 17l-5 5.5M7 31h7M50 31h7" stroke="url(#re-fp)" stroke-width="2.6" stroke-linecap="round"/>
    <path d="M6 47h52M14 53h36" stroke="url(#re-fp)" stroke-width="2.6" stroke-linecap="round" opacity=".6"/></svg>`,
  //By leewheel 20261115 第 5 个国度 Malfurion（鲜活世界服）徽标：新月托一片生命之叶
  living: `<svg viewBox="0 0 64 64" aria-hidden="true"><defs><linearGradient id="re-lv" x1="0" y1="1" x2="0" y2="0"><stop offset="0" stop-color="#2f9e5f"/><stop offset="1" stop-color="#a8f0b8"/></linearGradient></defs>
    <path d="M40 12a20 20 0 1 0 0 40 22 22 0 0 1 0-40Z" fill="url(#re-lv)"/>
    <path d="M25 45c10-1 17-8 18-19-11 1-18 8-18 19Z" fill="#fff6d8" opacity=".92"/>
    <path d="M25 46c3.5-6 7.5-10.5 12.5-14" stroke="#2f9e5f" stroke-width="2" stroke-linecap="round"/></svg>`,
};

const REALMS_INFO = {
  coa: { color: '#e8b04a', title: 'Conquest of Azeroth', sub: 'CoA', textKey: 'realms.coaText', text: 'The classic realm: the classes of Conquest of Azeroth, your characters and your bots of today.' },
  wildcard: { color: '#c27bff', title: 'Wildcard', sub: 'Darkmoon', textKey: 'realms.wildcardText', text: 'One class, the Hero: its spells and talents are drawn at random. A new game every time.' },
  reborn: { color: '#ff8a3d', title: 'Warcraft Reborn', sub: 'Bronzebeard', textKey: 'realms.rebornText', text: 'The ten original classes, reworked: classic Warcraft, plus.' },
  dawnrise: { color: '#5cc8ff', title: 'Free Pick', sub: 'Dawnrise', textKey: 'realms.dawnriseText', text: 'One class, the Hero: choose every spell and talent yourself, from every class. Bots play Heroes too, each with a preset build.', experimental: true, since: '2.8.2' },
  //By leewheel 20261115 第 5 个国度：Malfurion（鲜活世界服）——按官方新开服的样子开门，
  // 角色从零开始，机器人跟着玩家一起成长，公会/入侵/经济从第一天慢慢长起来。
  living: { color: '#7ddc8a', title: 'Malfurion', sub: 'Living World', textKey: 'realms.livingText', text: 'A new world opening like an official server: fresh characters, 1000 bots that level up with the players, guilds, invasions, and an auction house that fills up as the world grows.', since: '3.0' },
};
const realmEmblem = (key, size = 56) => `<span class="realm-emblem realm-${key} s${size}">${REALM_EMBLEMS[key] || ''}</span>`;
const realmTitle = key => REALMS_INFO[key]?.title || key;
// Short names, for the lights of the home page.
const realmShort = key => ({ coa: 'CoA', wildcard: 'Wildcard', reborn: 'Reborn', dawnrise: 'Free Pick', living: 'Malfurion' }[key] || key);

async function loadRealms() {
  const before = !!App.state.realms?.available;
  try { App.state.realms = await App.api.realmsStatus(); } catch (error) { App.state.realms = { error: translateError(error.message) }; }
  // The Realms tab exists only from CoA Bots 2.6 (or when realms were made): redraw the tabs when that changes.
  if (!!App.state.realms?.available !== before) { App.render(); return; }
  if (['realms', 'server', 'console', 'modules'].includes(App.state.tab)) App.refresh(App.state.tab);
  // A realm started or stopped from its card: the home page (status line, lights, Start/Stop) follows.
  const worlds = list => (list || []).filter(realm => ['running', 'starting'].includes(realm.state)).map(realm => `${realm.key}:${realm.state}`).sort().join(',');
  if (App.state.server && worlds(App.state.realms?.realms) !== worlds(App.state.server.realmsOn)) {
    App.state.server = await App.api.serverInfo().catch(() => App.state.server);
    if (App.state.tab === 'home') App.refresh('home');
  }
}
// The home page reads the realms too (every 10 s): a realm started from its card shows there without visiting its tab.
setInterval(() => { if (App.state.tab === 'home' && App.state.realms?.available && !App.state.realmBusy) loadRealms(); }, 10000);

// Every realm in the order of the page: CoA first, then the extra ones (created or not).
function realmList() {
  const r = App.state.realms;
  if (!r || r.error) return [];
  return [{ key: 'coa', ...r.coa, main: true }, ...r.realms];
}
const createdRealms = () => realmList().filter(realm => realm.main || !['absent', 'disabled'].includes(realm.state));

function realmStatePill(state, realm) {
  if (state === 'queued') return `<span class="pill warn"><i class="state-dot"></i>${esc(t('realms.queuedShort', 'Waiting'))}</span>`;
  const map = { lowmem: ['bad', 'realms.lowMemory', 'Low memory'], running: ['ok', 'realms.running', 'Running'], starting: ['warn', 'realms.starting', 'Starting…'], stopping: ['warn', 'realms.stopping', 'Stopping…'], stopped: ['', 'realms.stopped', 'Stopped'], disabled: ['', 'realms.disabled', 'Switched off'], foreign: ['bad', 'realms.foreign', 'Port used by another program'] };
  const [kind, key, text] = map[state] || map.stopped;
  return `<span class="pill ${kind}"><i class="state-dot"></i>${esc(t(key, text))}</span>`;
}

// The switch at the top of the settings and console pages: which realm the page works on.
function realmPicker(current, action) {
  const list = createdRealms();
  if (list.length < 2) return '';
  return `<div class="realm-picker" role="tablist" aria-label="${esc(t('realms.which', 'Realm'))}">${list.map(realm => `<button role="tab" class="realm-pick realm-${realm.key}${realm.key === current ? ' active' : ''}" data-action="${action}" data-key="${realm.key}" aria-selected="${realm.key === current}">${realmEmblem(realm.key, 22)}<span>${esc(realmTitle(realm.key))}</span>${realm.state === 'running' ? '<i class="state-dot on"></i>' : ''}</button>`).join('')}</div>`;
}

// The coloured line that says, on a page, which realm is being worked on.
function realmBanner(key, text) {
  return `<div class="realm-banner realm-${key}">${realmEmblem(key, 30)}<div><strong>${esc(realmTitle(key))}</strong><span>${esc(text)}</span></div></div>`;
}

// The line under the name says what is going on when it matters more than the description of the mode.
function realmNote(realm, working) {
  const line = (kind, text) => `<p class="realm-text realm-note ${kind}">${esc(text)}</p>`;
  if (realm.state === 'queued') return line('warn', t('realms.queuedText', 'Starts after {name}: the worlds start one after the other.', { name: realmTitle(realm.after || 'coa') }));
  if ((realm.state === 'starting' || working) && realm.firstStart) return line('info', t('realms.firstStart', 'First start: a few minutes (auction house, new bots). The next ones are quicker.'));
  if (realm.state === 'stopped' && realm.skipped?.reason === 'memory') return line('bad', t('realms.lowMemoryText', 'Not started with the server: {free} GB free, about {need} GB needed. Stop a realm or lower its bots.', { free: (realm.skipped.free / 1024).toFixed(1), need: (realm.skipped.need / 1024).toFixed(1) }));
  //By leewheel 2026年11月8日 端口被别的程序（常见：另一个整合包的同一个国度）占着时，必须说清是谁，
  // 不能让玩家以为“显示运行中但其实不是自己这个”。
  if (realm.state === 'foreign') return line('bad', t('realms.foreignText', 'Port {port} is used by another program ({other}). Close it, or give this realm another port in its settings.', { port: realm.worldPort, other: realm.other || 'unknown' }));
  //End By leewheel
  return '';
}

function realmCard(realm, busy) {
  const info = REALMS_INFO[realm.key];
  const working = busy === realm.key || (App.state.stoppingAll && ['running', 'starting'].includes(realm.state));
  const gear = realm.state === 'absent' ? '' : `<button class="card-gear" data-action="realm-card" data-key="${realm.key}" title="${esc(t('cards.gear', 'How this realm looks in the game\'s realm list'))}">${icon('settings')}</button>`;
  const head = `<header>${realmEmblem(realm.key, 56)}<div class="realm-name"><h2>${esc(info.title)}</h2><small>${esc(info.sub)}</small></div><div class="realm-side">${realmStatePill(realm.state === 'absent' ? 'disabled' : working && (App.state.realmBusyKind === 'stop' || App.state.stoppingAll) ? 'stopping' : working && realm.state === 'stopped' ? 'starting' : realm.state === 'stopped' && realm.skipped ? 'lowmem' : realm.state, realm)}${gear}</div></header>
    <div class="realm-about">${realmNote(realm, working) || `<p class="realm-text">${esc(t(info.textKey, info.text))}</p>`}${info.experimental || info.noBots ? `<p class="realm-text muted">${info.experimental ? `<span class="pill warn realm-exp">${esc(t('modules.experimental', 'Experimental'))}</span>` : ''}${info.noBots ? esc(t('realms.botsSoon', 'No bots for now: they come in a next version.')) : ''}</p>` : ''}</div>`;
  if (realm.state === 'absent') {
    const r = App.state.realms;
    const creatable = r.supported && realm.ready;
    const why = !r.supported && r.version ? t('realms.needVersion', 'Comes with CoA Bots 2.6 (this server: {version}).', { version: r.version })
      : r.supported && info.since ? t('realms.needSince', 'Comes with CoA Bots {version}: its update tool must know the databases of this realm.', { version: info.since })
      : r.supported ? t('realms.needNewer', 'Comes with CoA Bots 2.6: its update tool must know the databases of this realm.')
      : t('realms.needBots', 'Needs CoA Bots in this server.');
    return `<article class="realm-card realm-${realm.key} absent">${head}
      <ul class="realm-promise"><li>${icon('user')}${esc(t('realms.ownChars', 'Its own characters (your CoA characters stay where they are)'))}</li>${info.noBots ? '' : `<li>${icon('bot')}${esc(t('realms.ownBots', 'Its own bots, {n} to start with', { n: realm.key === 'living' ? 1000 : 150 }))}</li>`}<li>${icon('key')}${esc(t('realms.sameAccount', 'The same game accounts'))}</li></ul>
      <div class="realm-buttons">${creatable ? `<button class="button primary small wide" data-action="realm-create" data-key="${realm.key}" ${busy ? 'disabled' : ''}>${icon('play')}${esc(working ? t('realms.creating', 'Switching on…') : t('realms.activate', 'Switch on'))}</button>` : `<small class="muted">${esc(why)}</small>`}</div>
      <footer class="realm-more"><small class="muted">${creatable ? esc(working && App.state.realmLine ? App.state.realmLine : t('realms.createTime', 'About a minute.')) : ''}</small></footer>
    </article>`;
  }
  // Switched off: out of the realm list, everything kept; one click puts it back.
  if (realm.state === 'disabled') {
    return `<article class="realm-card realm-${realm.key} absent">${head}
      <ul class="realm-promise"><li>${icon('check')}${esc(t('realms.keptChars', 'Its characters and its bots are kept'))}</li><li>${icon('check')}${esc(t('realms.keptSettings', 'Its settings and modules are kept'))}</li><li>${icon('info')}${esc(t('realms.hidden', 'Out of the realm list of the game'))}</li></ul>
      <div class="realm-buttons"><button class="button primary small wide" data-action="realm-enable" data-key="${realm.key}" ${busy ? 'disabled' : ''}>${icon('play')}${esc(t('realms.activate', 'Switch on'))}</button></div>
      <footer class="realm-more"><small class="muted">${esc(t('realms.nothingDeleted', 'Nothing is deleted: switch it on whenever you want.'))}</small></footer>
    </article>`;
  }
  const on = ['running', 'starting'].includes(realm.state) || working;
  const stat = (label, value, hint, of) => `<div${hint ? ` title="${esc(hint)}"` : ''}><dt>${esc(label)}</dt><dd>${value === null || value === undefined || value === '' ? '—' : esc(String(value))}${of ? `<small>/${esc(String(of))}</small>` : ''}</dd></div>`;
  //By leewheel 20261208 bug_192 国度的运行状态里补上内存占用：这个国度自己的世界服吃掉多少内存，
  // 玩家开几个国度时要靠它判断还能不能再开一个（低内存提示里的"约需几 GB"就是这个量级）。
  // 没在跑就不显示这一格，不拿 0 或 — 占地方。
  const memoryStat = ['running', 'starting'].includes(realm.state) && realm.memory > 0
    ? stat(t('realms.memory', 'Memory'), formatBytes(realm.memory), t('realms.memoryHint', '这个国度的世界服进程现在占用的内存。'))
    : '';
  //End By leewheel
  const stats = `<dl class="realm-stats">${stat(t('realms.players', 'Players'), realm.state === 'running' ? realm.players : null)}${realm.state === 'running' && Number.isFinite(realm.online) ? stat(t('realms.bots', 'Bots'), realm.online, t('realms.botsHint', 'Bots in game now, out of the number set for this realm.'), realm.bots) : stat(t('realms.bots', 'Bots'), realm.bots)}${stat(t('realms.port', 'Port'), realm.worldPort, t('realms.portHint', 'The game reaches this realm on this port (the realm list gives it to the client).'))}${memoryStat}</dl>`;
  const startStop = on
    ? `<button class="button ghost small" data-action="realm-stop" data-key="${realm.key}" ${busy || realm.state === 'starting' ? 'disabled' : ''}>${icon('pause')}${esc(t('realms.stop', 'Stop'))}</button>`
    : `<button class="button primary small" data-action="realm-start" data-key="${realm.key}" ${busy || realm.state === 'queued' ? 'disabled' : ''}>${icon('play')}${esc(t('realms.start', 'Start'))}</button>`;
  //By leewheel 2026年11月9日 省电模式开关：国度里 10 分钟没有真人就让机器人休眠，有人进来立刻醒。
  const ecoInfo = App.state.realms?.eco || null;
  const ecoSwitch = key => {
    const info = ecoInfo?.realms?.[key] || null;
    const supported = ecoInfo?.supported !== false;
    const minutes = Math.max(1, Math.round(Number(ecoInfo?.after || 600000) / 60000));
    const asleep = info?.asleep === true;
    return `<label class="realm-auto${supported ? '' : ' off'}" title="${esc(supported ? t('realms.ecoHint', 'When nobody has been in this realm for {n} minutes, the bots far from players go to sleep; they wake as soon as a player is there.', { n: minutes }) : t('realms.ecoUnsupported', 'These bots are older than 2.9.1: they do not read the sleep setting again, so eco mode stays off.'))}"><input type="checkbox" data-action="realm-eco" data-key="${key}" ${info?.on === true ? 'checked' : ''} ${supported ? '' : 'disabled'}>${esc(t('realms.eco', 'Eco mode'))}${asleep ? `<em class="count">${esc(t('realms.ecoSleeping', 'sleeping'))}</em>` : ''}</label>`;
  };
  const more = realm.main
    ? `<label class="realm-auto"><input type="checkbox" data-action="realm-auto" data-key="coa" ${realm.autostart !== false ? 'checked' : ''}>${esc(t('realms.autostart', 'Start with the server'))}</label>${ecoSwitch('coa')}<small class="muted">${esc(t('realms.mainFoot', 'Its settings are the base of the other realms.'))}</small>`
    : `<label class="realm-auto"><input type="checkbox" data-action="realm-auto" data-key="${realm.key}" ${realm.autostart ? 'checked' : ''}>${esc(t('realms.autostart', 'Start with the server'))}</label>${ecoSwitch(realm.key)}
       <span class="realm-links"><button class="link-button" data-action="realm-logs" data-key="${realm.key}">${icon('book')}${esc(t('realms.logs', 'Logs'))}</button>
       <button class="link-button" data-action="realm-purge" data-key="${realm.key}" ${on || busy ? 'disabled' : ''} title="${esc(t('realms.purgeHint', 'Deletes the random bots of this realm only; they are made again at its next start.'))}">${icon('refresh')}${esc(t('realms.purge', 'New bots'))}</button>
       <button class="link-button" data-action="realm-backup" data-key="${realm.key}" ${on || busy ? 'disabled' : ''} title="${esc(t('realms.backupHint', '把这个国度的角色与机器人数据库整包备份到 Backups\\，出错时可以恢复'))}">${icon('database')}备份</button>
       <button class="link-button" data-action="realm-restore" data-key="${realm.key}" ${on || busy ? 'disabled' : ''} title="${esc(t('realms.restoreHint', '用这个国度的某一份备份覆盖现在的数据（会先给现在的状态再备份一份）'))}">${icon('download')}恢复备份</button>
       <button class="link-button danger" data-action="realm-reset" data-key="${realm.key}" ${on || busy ? 'disabled' : ''} title="${esc(t('realms.resetHint', '把这个国度恢复成全新的世界：先整包备份，再清空它的角色与机器人数据（世界库共用，不受影响）'))}">${icon('warning')}重置世界</button>
       <button class="link-button" data-action="realm-disable" data-key="${realm.key}" ${busy ? 'disabled' : ''} title="${esc(t('realms.disableHint', 'Stops it and takes it out of the realm list; nothing is deleted.'))}">${icon('close')}${esc(t('realms.disable', 'Switch off'))}</button></span>`;
  return `<article class="realm-card realm-${realm.key}${on ? ' on' : ''}">${head}${stats}
    <div class="realm-buttons">${startStop}<button class="button ghost small" data-action="realm-settings" data-key="${realm.key}">${icon('settings')}${esc(t('realms.settings', 'Settings'))}${realm.changed ? `<em class="count" title="${esc(t('realms.ownHint', '这个国度单独改过 {n} 项设置，点开设置可看明细', { n: realm.changed }))}">${realm.changed}</em>` : ''}</button><button class="button ghost small" data-action="realm-console" data-key="${realm.key}" ${realm.state === 'running' ? '' : 'disabled'}>${icon('terminal')}${esc(t('realms.console', 'Console'))}</button>${App.state.dashboard?.available ? `<button class="button ghost small" data-action="realm-dashboard" data-key="${realm.key}">${icon('chart')}${esc(t('realms.dashboard', 'Dashboard'))}</button>` : ''}</div>
    <footer class="realm-more">${more}</footer>
  </article>`;
}

function realmsPage() {
  //By leewheel 2026年12月7日 国度页标题旁加「角色转服」按钮：点开一个持久的转服界面（填账号→挑角色→转服）
  const head = `<div class="page-head"><div><p class="eyebrow">${esc(t('server.eyebrow', 'On this PC'))}</p><h1>${esc(t('tab.realms', 'Realms'))} <span class="pill warn">${esc(t('realms.beta', 'Beta'))}</span></h1></div>
    <div class="head-actions"><button class="button primary" data-action="transfer-dialog">${icon('swords')}${esc(t('transfer.title', '角色转服'))}</button></div></div>`;
  //By leewheel 2026-11-02 服务器信息还没读回来时先显示骨架，别闪一下"尚无服务器"
  if (!App.state.server) return `<div class="page classic">${head}${skeleton(3)}</div>`;
  if (!App.state.server.path) return `<div class="page classic">${head}${emptyState('globe', t('modules.noServer', 'No server yet'), t('modules.noServerText', 'Install or choose your server first.'))}</div>`;
  const r = App.state.realms;
  if (!r) return `<div class="page classic">${head}${skeleton(3)}</div>`;
  if (r.error) return `<div class="page classic">${head}${emptyState('warning', t('realms.error', 'The realms cannot be read'), r.error)}</div>`;
  //By leewheel 2026年11月19日 国度页加一排筛选标签（移植上游 0.4.3 的「按国度分页」思路，但做成可选）：
  // 默认还是「全部」平铺，五个国度一眼看全；人多卡挤时点某个国度只看它一张。选择记在 state 里，刷新不丢。
  const list = realmList();
  const view = App.state.realmView || '';
  const shown = view ? list.filter(realm => realm.key === view) : list;
  const tabs = `<nav class="realm-filter" role="tablist" aria-label="${esc(t('realms.which', '国度'))}">
      <button class="realm-filter-btn${view ? '' : ' active'}" role="tab" aria-selected="${view ? 'false' : 'true'}" data-action="realm-view" data-key="">${esc(t('realms.all', '全部'))}<small>${list.length}</small></button>
      ${list.map(realm => `<button class="realm-filter-btn${view === realm.key ? ' active' : ''}" role="tab" aria-selected="${view === realm.key}" data-action="realm-view" data-key="${esc(realm.key)}">${esc(realmTitle(realm.key))}${realm.state === 'running' ? '<i class="state-dot on"></i>' : realm.state === 'stopped' ? '' : `<small>${esc(realm.state === 'absent' ? t('realms.offShort', '未建') : realm.state === 'disabled' ? t('realms.offShort', '未建') : t('realms.startingShort', '启'))}</small>`}</button>`).join('')}
    </nav>`;
  return `<div class="page classic realms-page">${head}
    <p class="realms-lead">${esc(t('realms.lead', 'One server, several ways to play. Each realm has its own characters, bots and settings; the game accounts are shared: log in once, then pick the realm in the realm list of the game.'))}</p>
    ${list.length > 2 ? tabs : ''}
    <div class="realm-cards">${shown.map(realm => realmCard(realm, App.state.realmBusy || '')).join('')}</div>
  </div>`;
}

App.pages.realms = {
  render: realmsPage,
  mount() {
    markSeen('realms');
    if (!App.state.server) App.api.serverInfo().then(info => { App.state.server = info; App.refresh('realms'); loadRealms(); }).catch(() => {});
    else if (!App.state.realmsFresh) { App.state.realmsFresh = true; loadRealms(); }
  },
};

// The page follows the realms while it is shown (states, players), without redrawing during an action.
setInterval(() => { if (App.state.tab === 'realms' && !App.state.realmBusy && App.state.server?.path && !$('#dialog').open) loadRealms(); }, 8000);
// Known once a server is chosen, so the tab shows up (or not) without visiting a page first.
// Read again every 15 s while the tab is hidden or unreadable (a server updated to 2.6, another server chosen):
// the tab appears without restarting the launcher.
let realmsCheckedAt = 0;
let realmsRoot = '';
setInterval(() => {
  const root = App.state.server?.path;
  if (!root || App.state.realmBusy) return;
  const stale = !App.state.realms || realmsRoot !== root || ((!App.state.realms.available || App.state.realms.error) && Date.now() - realmsCheckedAt > 15000);
  if (!stale) return;
  realmsCheckedAt = Date.now();
  realmsRoot = root;
  loadRealms();
}, 2000);

async function realmAction(key, work, kind = '') {
  App.state.realmBusy = key;
  App.state.realmBusyKind = kind;
  App.refresh(App.state.tab);
  try { await work(); }
  finally { App.state.realmBusy = ''; App.state.realmBusyKind = ''; await loadRealms(); }
}

Object.assign(App.actions, {
  'realm-create': button => guard(async () => {
    const key = button.dataset.key;
    const name = realmTitle(key);
    if (!await confirmDialog({ title: t('realms.activateTitle', 'Switch the {name} realm on?', { name }), body: esc(t('realms.activateBody', 'The first time, its two databases are made (its characters and its bots, about a minute) and it is added to the realm list of the game. Your Conquest of Azeroth characters and bots are not touched. You can switch it off again at any time.')), confirm: t('realms.activate', 'Switch on') })) return;
    const off = App.api.onRealmsProgress(line => { App.state.realmLine = line; App.refresh('realms'); });
    try { await realmAction(key, () => App.api.realmsCreate(key, {})); }
    finally { off(); App.state.realmLine = ''; }
    toast(t('realms.activated', '{name} is on: start it, then pick it in the realm list of the game.', { name }), 'success');
  }, button),
  'realm-start': button => guard(async () => {
    const key = button.dataset.key;
    if (key !== 'coa') {
      const memory = await App.api.realmsMemory(key).catch(() => null);
      if (memory && !memory.enough && !await confirmDialog({ title: t('realms.memoryTitle', 'Not much free memory'), body: esc(t('realms.memoryBody', '{name} needs about {need} GB with its bots, and {free} GB are free. The whole PC may slow down. Stop another realm or lower its bots first, or start anyway.', { name: realmTitle(key), need: (memory.need / 1024).toFixed(1), free: (memory.free / 1024).toFixed(1) })), confirm: t('realms.startAnyway', 'Start anyway'), danger: true })) return;
    }
    toast(t('realms.startingLong', 'Starting {name}… the first start with bots takes a few minutes.', { name: realmTitle(key) }));
    await realmAction(key, () => App.api.realmsStart(key));
    toast(t('realms.started', '{name} is running.', { name: realmTitle(key) }), 'success');
  }, button),
  'realm-stop': button => guard(async () => {
    const key = button.dataset.key;
    await realmAction(key, () => App.api.realmsStop(key), 'stop');
    toast(t('realms.stopped2', '{name} is stopped.', { name: realmTitle(key) }), 'success');
  }, button),
  'realm-auto': input => guard(async () => { await App.api.realmsOptions(input.dataset.key, { autostart: input.checked }); await loadRealms(); }),
  //By leewheel 2026年11月9日 省电模式：勾上就写入该国度存档，取消立刻把原值还回 playerbots.conf
  'realm-eco': input => guard(async () => {
    try { await App.api.realmsEco(input.dataset.key, input.checked); }
    catch (error) { input.checked = !input.checked; throw error; }
    await loadRealms();
    toast(input.checked ? t('realms.ecoOn', 'Eco mode on: the bots sleep when nobody is in for a while.') : t('realms.ecoOff', 'Eco mode off: the bots stay on.'), 'success');
  }),
  'realm-logs': button => guard(() => App.api.realmsOpenLogs(button.dataset.key)),
  //By leewheel 2026年11月19日 国度级备份 / 恢复 / 重置世界（危险动作：先备份 + 二次确认）
  'realm-backup': button => guard(async () => {
    const key = button.dataset.key;
    const release = holdDialog('正在备份国度', `正在把这个国度的角色与机器人数据库打包到 Backups\\，可能要几分钟。请保持启动器开着。`);
    try {
      const result = await App.api.realmsBackup(key);
      release();
      toast(`备份完成：${result.name}（${(result.size / 1048576).toFixed(1)} MB）`, 'success');
    } catch (error) { release(); throw error; }
  }),
  'realm-restore': button => guard(async () => {
    const key = button.dataset.key;
    const { backups } = await App.api.realmsBackups(key).catch(() => ({ backups: [] }));
    if (!backups.length) { toast('这个国度还没有备份：先点「备份」做一份。', 'error'); return; }
    const rows = backups.slice(0, 8).map(item => `<li><button class="link-button" data-pick="${esc(item.file)}">${esc(item.name)}</button> <small class="muted">${(item.size / 1048576).toFixed(1)} MB</small></li>`).join('');
    const picked = await new Promise(resolve => {
      dialog.open(`${dialog.header('恢复这个国度的备份', '选一份备份覆盖现在的数据（恢复前会先把现在的状态再备份一份）')}<div class="dialog-content"><ul class="plain-list">${rows}</ul></div><footer class="dialog-foot"><button class="button ghost" data-close="1">取消</button></footer>`, 'small');
      const element = $('#dialog');
      const done = value => { element.removeEventListener('click', onClick); dialog.close(); resolve(value); };
      const onClick = event => {
        const pick = event.target.closest('[data-pick]');
        if (pick) done(pick.dataset.pick);
        else if (event.target.closest('[data-close]')) done('');
      };
      element.addEventListener('click', onClick);
    });
    if (!picked) return;
    const release = holdDialog('正在恢复备份', '先给现在的状态备份一份，再导入选中的备份，可能要几分钟。请保持启动器开着。');
    try { const result = await App.api.realmsRestore(key, picked); release(); toast(`已恢复：${result.restored}${result.safety ? `（恢复前的状态已备份为 ${result.safety}）` : ''}`, 'success'); }
    catch (error) { release(); throw error; }
  }),
  'realm-reset': button => guard(async () => {
    const key = button.dataset.key;
    const realm = (App.state.realms?.realms || []).find(item => item.key === key);
    const name = realm?.name || realmTitle(key);
    const typed = await new Promise(resolve => {
      dialog.open(`${dialog.header('重置这个国度', '把这个国度恢复成全新的世界')}<div class="dialog-content"><p>要让 <strong>${esc(name)}</strong> 从零开始：先整包备份这个国度的角色与机器人数据库，再清空它们。世界数据（acore_world）五个国度共用，不会被清空。</p><p class="muted small">确认请把国度名原样输入下面（游戏国度列表里显示的那个名字）：</p><input class="text-input" id="reset-name" autocomplete="off" spellcheck="false" placeholder="${esc(name)}"></div><footer class="dialog-foot"><button class="button ghost" data-close="1">取消</button><button class="button danger" data-ok="1">重置世界</button></footer>`, 'small');
      const element = $('#dialog');
      const done = value => { element.removeEventListener('click', onClick); dialog.close(); resolve(value); };
      const onClick = event => {
        if (event.target.closest('[data-ok]')) done($('#reset-name')?.value || '');
        else if (event.target.closest('[data-close]')) done('');
      };
      element.addEventListener('click', onClick);
    });
    if (!typed) return;
    const release = holdDialog('正在重置世界', '先整包备份，再清空这个国度的角色与机器人数据（可能要几分钟）。请保持启动器开着。');
    try { const result = await App.api.realmsReset(key, typed); release(); toast(`已重置：清空 ${result.tables} 张表，备份在 ${result.name}`, 'success'); }
    catch (error) { release(); throw error; }
  }),
  'realm-purge': button => guard(async () => {
    const key = button.dataset.key;
    //By leewheel 2026年11月19日 清机器人会连它们的拍卖一起清（玩家的拍卖不动，出过价的按邮件退钱）；
    // 拍卖行机器人（AHBOT）的拍卖给一个勾选，默认一起清（它们本来就是铺货用的）。
    let house = true;
    const onChange = event => { if (event.target?.id === 'purge-house') house = event.target.checked; };
    document.addEventListener('change', onChange);
    const body = `${esc(t('realms.purgeBody2', '这个国度的随机机器人会被删除，连同它们挂的拍卖（玩家的拍卖不动；给这些拍卖出过价的玩家，钱会按拍卖邮件退回）。下次启动服务器时会重新生成机器人，其它国度不受影响。'))}</p><p><label class="check-line"><input type="checkbox" id="purge-house" checked> ${esc(t('realms.purgeHouse', '连拍卖行机器人的拍卖也一起清空'))}</label>`;
    let ok = false;
    try {
      ok = await confirmDialog({ title: t('realms.purgeTitle', '重新生成「{name}」的机器人？', { name: realmTitle(key) }), body, confirm: t('realms.purge', '新机器人'), danger: true });
    } finally { document.removeEventListener('change', onChange); }
    if (!ok) return;
    const release = holdDialog(t('server.purgingTitle', '正在重建机器人'), t('realms.purgingLong', '正在重建「{name}」的机器人：它会自己启动、删除、再停下（几分钟）。', { name: realmTitle(key) }));
    let purged = null;
    try { await realmAction(key, async () => { const result = await App.api.realmsPurge(key, { house }); purged = result?.purged || null; return result; }); }
    finally { release(); }
    toast(purged
      ? t('realms.purged2', '完成：机器人会在下次启动时重新生成。清掉 {auctions} 个拍卖，退回 {refunds} 笔竞价（{money} 铜）。', { auctions: purged.auctions || 0, refunds: purged.refunds || 0, money: purged.refunded || 0 })
      : t('realms.purged', '完成：机器人会在下次启动时重新生成。'), 'success');
  }, button),
  'realm-disable': button => guard(async () => {
    const key = button.dataset.key;
    const name = realmTitle(key);
    if (!await confirmDialog({ title: t('realms.disableTitle', 'Switch {name} off?', { name }), body: esc(t('realms.disableBody', 'Its world stops and it leaves the realm list of the game. Its characters, its bots and its settings are kept: switch it on again whenever you want.')), confirm: t('realms.disable', 'Switch off') })) return;
    await realmAction(key, () => App.api.realmsDisable(key, true));
    toast(t('realms.disabledDone', '{name} is switched off. Nothing was deleted.', { name }), 'success');
  }, button),
  'realm-enable': button => guard(async () => {
    const key = button.dataset.key;
    await realmAction(key, () => App.api.realmsDisable(key, false));
    toast(t('realms.enabledDone', '{name} is back in the realm list: start it when you want.', { name: realmTitle(key) }), 'success');
  }, button),
  'realm-settings': button => { App.state.confRealm = button.dataset.key; App.state.pending = {}; App.state.conf = null; App.state.srvTab = 'settings'; App.go('server'); loadConf(); },
  'realm-console': button => { App.state.consoleRealm = button.dataset.key; App.go('console'); },
  // The bots dashboard on this realm: started first when it is not running yet.
  //By leewheel 2026年12月2日 改成就地嵌进启动器的「机器人面板」页（原来是弹系统浏览器）。
  // 国度要带过去：存进 dashRealm，面板页取地址时作为 ?realm= 传给面板（2.8 起支持，旧版忽略）。
  'realm-dashboard': button => guard(async () => {
    if (!App.state.dashboard?.running) App.state.dashboard = await App.api.startDashboard();
    App.state.dashRealm = button.dataset.key;
    App.state.dashboardEmbed = null;
    App.go('dashboard');
  }, button),
  'conf-realm': button => {
    if (Object.keys(App.state.pending).length) { toast(t('realms.saveFirst', 'Save or discard your changes first.'), 'error'); return; }
    App.state.confRealm = button.dataset.key; App.state.conf = null; App.refresh('server'); loadConf();
  },
  'console-realm': button => { App.state.consoleRealm = button.dataset.key; App.render(); },
});

// ---------------------------------------------------------------- modules of a realm (Modules tab, realm picked)
const REALM_MODULES = {
  bots: { art: 'squidbots', icon: 'bot', title: () => 'SquidBots', textKey: 'realms.modBots', text: 'The random bots and the group AI of this realm. Off, the realm is for players only.' },
  ahbot: { art: 'ahbot', icon: 'coin', title: () => t('modules.ahbot', 'Auction house'), textKey: 'realms.modAhbot', text: 'Gavelgrin keeps the auction house of this realm busy; he gets his own character in this realm.' },
  manastorm: { art: 'manastorm', icon: 'play', title: () => 'Manastorm Endless', textKey: 'realms.modManastorm', text: 'Endless runs of Manastorm rooms. Every player needs the updated client files.' },
  rotation: { art: 'rotation', icon: 'refresh', title: () => t('modules.rotation', 'Rotation assistant'), textKey: 'realms.modRotation', text: 'One button that casts the next spell of your rotation.' },
  multirace: { art: '', icon: 'user', title: () => 'Multirace', textKey: 'realms.modMultirace', text: 'More playable races.' },
};

async function loadRealmModules(key) {
  try { App.state.realmModules = { key, list: await App.api.realmsModules(key) }; } catch (error) { App.state.realmModules = { key, error: translateError(error.message) }; }
  if (App.state.tab === 'modules') App.refresh('modules');
}

function realmModulesView(key) {
  const data = App.state.realmModules;
  if (!data || data.key !== key) { loadRealmModules(key); return skeleton(3); }
  if (data.error) return emptyState('warning', t('modules.error', 'The modules cannot be read'), data.error);
  const realm = realmList().find(item => item.key === key);
  const running = ['running', 'starting'].includes(realm?.state);
  const shown = data.list.filter(module => module.origin !== 'mode');
  const absent = data.list.filter(module => module.origin === 'mode').map(module => REALM_MODULES[module.id].title());
  const stopFirst = running ? `<p class="module-note">${icon('info')}${esc(t('realms.modStop', 'Stop this realm to switch a module: it is read when the realm starts.'))}</p>` : '';
  const cards = shown.map(module => {
    const info = REALM_MODULES[module.id];
    //By leewheel 20261208 bug_192 国度页的模块来源也照这个口径：写「沿用基础」，不再提 CoA（玩家把 CoA 叫基础）。
    const tag = module.origin === 'own'
      ? `<span class="origin own">${esc(t('realms.fromRealm', 'This realm only'))}<button class="link-button" data-action="realm-module" data-key="${key}" data-id="${module.id}" data-state="coa" ${running ? 'disabled' : ''}>${icon('refresh')}${esc(t('realms.backToCoa', 'Back to the base value ({value})', { value: module.coaOn ? t('realms.on', 'on') : t('realms.off', 'off') }))}</button></span>`
      : `<span class="origin coa">${esc(t('realms.fromCoa', 'Along the base'))}</span>`;
    //End By leewheel
    return `<section class="panel module-card">${info.art ? moduleArt(info.art) : ''}<header><h2>${icon(info.icon)}${esc(info.title())}</h2><button class="switch ${module.on ? 'on' : ''}" data-action="realm-module" data-key="${key}" data-id="${module.id}" data-state="${module.on ? 'off' : 'on'}" ${running ? 'disabled' : ''} role="switch" aria-checked="${module.on}"><span></span></button></header>
      <p class="muted">${esc(t(info.textKey, info.text))}</p>
      <p class="module-origin">${tag}</p>${stopFirst}
    ${module.id === 'ahbot' && module.on ? `<div class="button-row module-actions"><button class="button ghost small" data-action="realm-ahbot-settings" data-key="${key}">${icon('settings')}${esc(t('ah.settings', 'Settings'))}</button></div>` : ''}</section>`;
  }).join('');
  const note = absent.length ? `<p class="modules-foot">${icon('info')} ${esc(t('realms.modAbsent', 'Not in this game mode: {list}.', { list: absent.join(', ') }))}</p>` : '';
  return `<div class="grid-2 modules realm-mods">${cards}</div>${note}`;
}

// The realm picker and its banner above the modules (only when a realm exists besides CoA).
function modulesRealmHead(key) {
  if (createdRealms().length < 2) return '';
  return realmPicker(key, 'modules-realm') + realmBanner(key, key === 'coa'
    ? t('realms.modCoa', 'The modules of Conquest of Azeroth. The other realms follow them, except the ones they change.')
    : t('realms.modRealm', 'The modules of this realm. "Along the base" means the base value; switch one and it becomes this realm\'s own.'));
}

Object.assign(App.actions, {
  'modules-realm': button => { App.state.modRealm = button.dataset.key; App.state.realmModules = null; App.refresh('modules'); },
  'realm-ahbot-settings': button => guard(() => ahbotDialog(button.dataset.key), button),
  'realm-module': button => guard(async () => {
    const { key, id, state } = button.dataset;
    const list = await App.api.realmsModule(key, id, state);
    App.state.realmModules = { key, list };
    toast(t('modules.restartNeeded', 'Saved: it applies at the next start of the server.'), 'success');
    App.refresh('modules');
    loadRealms();
  }, button),
});

// "Start the server" could not start a realm: say which and why (the card also says it for the memory).
App.api.onRealmsFailed?.(failed => {
  for (const item of failed || []) {
    const name = item.key ? realmTitle(item.key) : t('tab.realms', 'Realms');
    toast(item.error === 'memory' ? t('realms.failedMemory', '{name} was not started: not enough free memory.', { name }) : t('realms.failed', '{name} did not start: {error}', { name, error: translateError(item.error) }), 'error');
  }
  loadRealms();
});

// ---------------------------------------------------------------- the realm's card in the game (realm list)
async function realmCardDialog(key) {
  const data = await App.api.cardsGet();
  const card = data.cards.realms[key];
  const option = (value, label, current) => `<option value="${esc(value)}" ${String(current) === String(value) ? 'selected' : ''}>${esc(label)}</option>`;
  const titled = id => data.images.find(item => item.id === id)?.title;
  const off = data.perRealm ? '' : 'disabled';
  const row = (label, help, control) => `<div class="ah-row"><div><strong>${esc(label)}</strong>${help ? `<small>${esc(help)}</small>` : ''}</div>${control}</div>`;
  dialog.open(`${dialog.header(t('cards.title', 'Card in the realm list'), realmTitle(key))}<div class="dialog-content ah-settings">
    <p class="muted small">${esc(t('cards.hint', 'What players see when they pick a realm in the game. Applied at the next start of the server (login server).'))}</p>
    ${row(t('cards.name', 'Realm name'), key === 'coa' && !card.name ? t('cards.nameCoa', 'Empty: the name chosen in Who can join ({name}).', { name: data.coaName }) : t('cards.nameHint', 'No « - » (the game cuts the name there).'), `<input id="card-name" maxlength="24" value="${esc(card.name || (key === 'coa' ? data.coaName.split(' - ')[0] : ''))}">`)}
    ${row(t('cards.subtitle', 'Subtitle'), t('cards.subtitleHint', 'A line under the name, like « Warcraft Reborn ». Optional.'), `<input id="card-subtitle" maxlength="24" value="${esc(card.subtitle)}">`)}
    ${row(t('cards.mode', 'Game mode'), t('cards.modeHint', 'The icon and the mode named on the card.'), `<select id="card-mode">${data.modes.map(mode => option(mode.id, mode.name, card.mode)).join('')}</select>`)}
    ${row(t('cards.image', 'Background'), t('cards.imageHint', 'An image with a title (★) shows that title instead of the realm name.'), `<select id="card-image" ${off}>${data.images.map(image => option(image.id, `${image.id}${image.title ? ' ★' : ''}`, card.image)).join('')}</select>`)}
    <p class="ah-warn" id="card-title-note" ${titled(card.image) ? '' : 'hidden'}>${icon('info')}<span>${esc(t('cards.titleNote', 'This background draws its own big title: it shows instead of the realm name (your subtitle stays under it).'))}</span></p>
    ${row(t('cards.description', 'Description'), t('cards.descriptionHint', 'A text chosen among those of the game (it cannot be typed).'), `<select id="card-description" ${off}>${data.descriptions.map(item => option(item.id, item.id ? item.name : t('cards.noText', 'No text'), card.description)).join('')}</select>`)}
    ${data.perRealm ? '' : `<p class="ah-warn">${icon('info')}<span>${esc(t('cards.needsCore', 'Background and description per realm come with the next server core (CoA Bots 2.8). Until then: the game mode, the name and the expansion.'))}</span></p>`}
    ${row(t('cards.expansion', 'Expansion shown (every realm)'), t('cards.expansionHint', 'Vanilla (Progressive) as on the official realms.'), `<select id="card-expansion">${[[0, 'Vanilla (Progressive)'], [1, 'The Burning Crusade'], [2, 'Wrath of the Lich King']].map(([id, label]) => option(id, label, data.cards.expansion)).join('')}</select>`)}
    <div class="button-row"><button class="link-button" data-action="realm-card-default" data-key="${key}">${icon('refresh')}${esc(t('cards.default', 'Back to the official look'))}</button></div>
  </div><footer class="dialog-foot"><button class="button ghost" data-action="dialog-close">${esc(t('common.cancel', 'Cancel'))}</button><button class="button primary" data-action="realm-card-save" data-key="${key}">${esc(t('common.save', 'Save'))}</button></footer>`, 'form');
  App.state.cardsData = data;
  $('#card-image').addEventListener('change', event => { $('#card-title-note').hidden = !titled(event.target.value); });
}
const CARD_DEFAULTS = { coa: { mode: 11, image: 'Voljin', description: 13977864, subtitle: '' }, wildcard: { mode: 6, image: 'Darkmoon', description: 13977904, name: 'Darkmoon', subtitle: '' }, reborn: { mode: 12, image: 'Bronzebeard', description: 1397607, name: 'Bronzebeard', subtitle: 'Warcraft Reborn' }, dawnrise: { mode: 9, image: 'Dawnrise', description: 13977920, name: 'Dawnrise', subtitle: 'Free Pick' }, living: { mode: 11, image: 'Malfurion', description: 13977864, name: '', subtitle: 'New server' } };
Object.assign(App.actions, {
  //By leewheel 2026年11月19日 国度筛选标签：'' = 全部，其它 = 只看这个国度（只影响显示，不改任何数据）
  'realm-view': button => { App.state.realmView = button.dataset.key || ''; App.refresh('realms'); },
  'realm-card': button => guard(() => realmCardDialog(button.dataset.key), button),
  'realm-card-default': button => {
    const base = CARD_DEFAULTS[button.dataset.key];
    if (base.name !== undefined) $('#card-name').value = base.name;
    $('#card-subtitle').value = base.subtitle;
    $('#card-mode').value = String(base.mode);
    $('#card-image').value = base.image;
    $('#card-description').value = String(base.description);
    $('#card-expansion').value = '0';
  },
  'realm-card-save': button => guard(async () => {
    const key = button.dataset.key;
    const cards = App.state.cardsData.cards;
    const realms = { ...cards.realms, [key]: { mode: Number($('#card-mode').value), image: $('#card-image').value, description: Number($('#card-description').value), name: $('#card-name').value.trim(), subtitle: $('#card-subtitle').value.trim() } };
    const result = await App.api.cardsSave({ expansion: Number($('#card-expansion').value), realms });
    dialog.close();
    //By leewheel 2026年11月19日 保存后登录服会自动重启：shown==='now' 表示列表此刻就生效（重开列表看）
    toast(result.shown === 'now'
      ? t('cards.savedNow', '已保存：游戏的国度列表现在就显示（重新打开国度列表看）')
      : result.authRunning
        ? t('cards.savedRunning', '已保存：登录服不是本启动器起的，下次启动服务器时生效')
        : t('cards.saved', '已保存：下次启动服务器时生效'), 'success');
    loadRealms();
  }, button),
});
