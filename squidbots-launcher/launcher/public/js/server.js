'use strict';
// "Local server": the repack and its bots on this PC — services, installation and updates,
// backups, moving to a new version, and the bot settings that matter.

const SERVICE_STATE = {
  running: ['on', () => t('server.running', 'Running')],
  starting: ['busy', () => t('server.starting', 'Starting…')],
  stopping: ['busy', () => t('server.stopping', 'Stopping…')],
  stopped: ['off', () => t('server.stopped', 'Stopped')],
  foreign: ['busy', () => t('server.foreign', 'Port used by another program')],
  unknown: ['unknown', () => t('server.unknown', 'Unknown')],
};
const SRV_TABS = [['settings', 'settings', 'srv.tab.settings', 'Server settings'], ['services', 'layers', 'srv.tab.services', 'Services'], ['install', 'download', 'srv.tab.install', 'Installation'], ['backups', 'database', 'srv.tab.backups', 'Backups']];
const UPGRADE_STEPS = [['stop', 'srv.step.stop', 'Stop the server'], ['install', 'srv.step.install', 'Install the new version'], ['prepare', 'srv.step.prepare', 'Create its database'], ['bots', 'srv.step.bots', 'Put the bots back'], ['migrate', 'srv.step.migrate', 'Copy accounts, characters and bots'], ['settings', 'srv.step.settings', 'Carry your settings over'], ['switch', 'srv.step.switch', 'Switch to the new version']];
const pendingKey = (file, key) => `${file}|${key}`;
const worldRunning = info => (info?.services || []).some(service => service.id === 'world' && service.state === 'running');

async function loadServer() {
  try { App.state.server = await App.api.serverInfo(); }
  catch (error) { App.state.server = { error: translateError(error.message) }; }
  App.refresh('server');
  loadServerTab();
}

function loadServerTab(force = false) {
  const s = App.state;
  if (!s.server?.path) return;
  if (s.srvTab === 'settings' && (force || !s.conf)) loadConf();
  //By leewheel 2026年11月8日 机器人名字前缀要读库：进设置页时拉一次，拿到就不再拉（失败也不反复请求，给「重试」按钮）
  if (s.srvTab === 'settings' && !s.botPrefix) {
    loadBotPrefix().then(() => { if (s.srvTab === 'settings') App.refresh('server'); }).catch(() => {});
  }
  if (s.srvTab === 'backups' && (force || !s.backups)) { loadBackups(); App.api.achievementsSize().then(size => { s.achSize = size; if (s.srvTab === 'backups') App.refresh('server'); }).catch(() => {}); }
  if (s.srvTab === 'modules' && (force || !s.modules)) loadModules();
  if (s.srvTab === 'upgrade' && (force || !s.upgrade)) loadUpgrade();
}

// ---------------------------------------------------------------- services
function servicesView(info) {
  const running = info.services.filter(service => service.state === 'running').length;
  const all = running === info.services.length;
  const any = info.services.some(service => !['stopped', 'unknown', 'foreign'].includes(service.state));
  // While something starts or stops, say so: "stopped" only when every service really is.
  const moving = info.services.find(service => service.state === 'starting' || service.state === 'stopping');
  const summary = moving
    ? `<div class="summary busy"><span class="light busy"></span><div><strong>${esc(moving.updating
      ? t('server.updating', '正在应用数据库更新…')
      : moving.state === 'starting' ? t('server.startingAll', 'Starting the server…') : t('server.stoppingAll', 'Stopping the server…'))}</strong><small>${esc(moving.updating
      ? t('server.updatingHint', '装完或更新后的第一次启动要先导入数据库里的更新，可能要几分钟；日志还在动就是在干活，别关启动器。')
      : t('server.keepOpen', 'Keep the launcher open until it is done.'))}</small></div></div>`
    : `<div class="summary ${all ? 'on' : running ? 'partial' : 'off'}"><span class="light ${all ? 'on' : running ? 'busy' : 'off'}"></span><div><strong>${esc(all ? t('server.allGood', 'Everything is running') : running ? t('server.partial', '{n} of {total} services running', { n: running, total: info.services.length }) : t('server.allStopped', 'The server is stopped'))}</strong><small>${esc(all ? t('server.allGoodHint', 'Set the server address to 127.0.0.1 and play.') : t('server.startHint', 'Start the services in order: database, login, world.'))}</small></div></div>`;
  const list = info.services.map(service => {
    const [kind, label] = SERVICE_STATE[service.state] || SERVICE_STATE.unknown;
    //By leewheel 2026年11月19日 超时后仍在应用数据库更新：不要显示成“启动中”让人以为卡死，直接说明在更新
    const text = service.updating ? t('server.updating', '正在应用数据库更新…') : label();
    return `<div class="service"><span class="light ${kind}"></span><div class="service-text"><strong>${esc(service.name)}${service.variant ? ` <span class="pill info">${icon('bot')}${esc(service.variant)}</span>` : ''}</strong><small>${esc(text)} · ${esc(t('server.port', 'port {port}', { port: service.port }))}${service.other ? ` · ${esc(service.other)}` : ''}</small></div>
      <button class="button ghost small" data-action="service-log" data-id="${esc(service.id)}">${esc(t('server.log', 'Log'))}</button>
      ${service.state === 'running' ? `<button class="button ghost small" data-action="service-stop" data-id="${esc(service.id)}">${esc(t('server.stop', 'Stop'))}</button>` : `<button class="button ghost small" data-action="service-start" data-id="${esc(service.id)}" ${info.installed && service.state === 'stopped' ? '' : 'disabled'}>${esc(t('server.start', 'Start'))}</button>`}</div>`;
  }).join('');
  const restart = `<label class="check page-option"><input type="checkbox" data-setting="restartWorldOnCrash" data-page-setting="1" ${App.state.settings.restartWorldOnCrash ? 'checked' : ''}><span>${esc(t('settings.restartOnCrash', 'Start the world again after a crash (3 times an hour at most)'))}</span></label>`;
  //By leewheel 2026年11月5日 进页面先把游戏内时间读出来（只读一次）
  if (!App.state.clock && App.api.getClock) App.api.getClock().then(clock => { App.state.clock = clock; if (App.state.tab === 'server') App.refresh('server'); }).catch(() => {});
  return `${restart}<div class="grid-2">
    <section class="panel" id="srv-services"><header><h2>${icon('layers')}${esc(t('server.services', 'Services'))}</h2><div class="button-row"><button class="button primary small" data-action="service-start-all" ${info.installed ? '' : 'disabled'}>${icon('play')}${esc(t('server.startAll', 'Start all'))}</button><button class="button ghost small" data-action="service-stop-all" ${any ? '' : 'disabled'}>${icon('pause')}${esc(t('server.stopAll', 'Stop all'))}</button></div></header>
      ${summary}<div class="service-list">${list}</div></section>
    <section class="panel"><header><h2>${icon('user')}${esc(t('server.account', 'Game account'))}</h2></header>
      <p class="muted">${esc(t('server.accountHint', 'Create the account you log in with on your own server. The worldserver must be running.'))}</p>
      <form id="game-account" class="form-grid"><input id="ga-name" maxlength="17" placeholder="${esc(t('server.accountName', 'Account name'))}" autocomplete="off"><input id="ga-password" type="password" maxlength="16" placeholder="${esc(t('server.password', 'Password'))}" autocomplete="new-password"><label class="check"><input type="checkbox" id="ga-gm" class="ga-gm"><span>${esc(t('server.gm', 'Game master'))}</span></label><button class="button primary small" type="submit" ${worldRunning(info) ? '' : 'disabled'}>${esc(t('server.create', 'Create'))}</button><button class="button ghost small" type="button" data-action="account-password" title="${esc(t('server.passwordHint', 'Give this existing account the password typed here'))}" ${worldRunning(info) ? '' : 'disabled'}>${esc(t('server.newPassword', 'New password'))}</button></form>
      ${(info.bots?.installed || info.botsBuiltIn) && info.canPurgeBots ? `<div class="line-action">${icon('bot')}<span>${esc(t('server.purgeHint', 'Bots acting strangely after an update? Recreate them: your own characters stay.'))}</span><button class="button ghost small" data-action="purge-bots" ${worldRunning(info) ? 'disabled' : ''}>${esc(t('server.purge', 'Recreate the bots'))}</button>${worldRunning(info) ? `<small class="muted purge-stop">${esc(t('server.purgeStop', 'Stop the server first.'))}</small>` : ''}</div>` : ''}
      ${clockView(info)}
    </section></div>`;
}

//By leewheel 2026年11月5日 游戏内时间设置（老大要求放在“设置 → 服务 → 游戏账号”下面）：
// 玩家多在下班后玩，游戏里一直是晚上；这里可选“跟随电脑本地时间”或“固定时刻”（例如 08:00 白天），
// 写进 configs\modules\coa.conf 的 CoA.Clock.*，重启服务器后登录即按新时间。
function clockView(info) {
  const clock = App.state.clock || { mode: 0, hour: 8, minute: 0 };
  const fixed = Number(clock.mode) === 1;
  const time = `${String(clock.hour ?? 8).padStart(2, '0')}:${String(clock.minute ?? 0).padStart(2, '0')}`;
  return `<div class="clock-box">
    <h3>${icon('clock')}${esc(t('server.clock', '游戏内时间'))}</h3>
    <p class="muted small">${esc(t('server.clockHint', '玩家晚上上线也能看到白天：改完重启服务器生效；默认跟随电脑本地时间。'))}</p>
    <label class="check"><input type="radio" name="clock-mode" value="0" data-action="clock-mode" ${fixed ? '' : 'checked'}><span>${esc(t('server.clockLocal', '跟随电脑本地时间'))}</span></label>
    <label class="check"><input type="radio" name="clock-mode" value="1" data-action="clock-mode" ${fixed ? 'checked' : ''}><span>${esc(t('server.clockFixed', '固定时刻（每天这个时间开始）'))}</span></label>
    <div class="clock-row"><input type="time" id="clock-time" value="${esc(time)}" ${fixed ? '' : 'disabled'}><button class="button primary small" data-action="clock-save">${esc(t('server.clockSave', '保存'))}</button></div>
    <p class="muted small">${esc(t('server.clockRestart', '保存后需要重启服务器才会生效。'))}</p>
  </div>`;
}

// ---------------------------------------------------------------- installation
// The repack comes from Jealous: the player downloads the zip, the launcher checks it and unpacks it.
function importView(info) {
  const server = App.state.config.server || {};
  const p = App.state.importProgress;
  const pct = p?.total ? Math.floor((100 * p.done) / p.total) : null;
  const working = p ? `<div class="hero-progress"><div class="progress${pct === null ? ' indeterminate' : ''}"><span data-pct="${pct ?? 30}"></span></div><span>${pct === null ? '' : `${pct}%`}</span></div><p class="muted small">${esc(p.phase === 'hash' ? t('import.hashing', 'Checking the zip…') : t('import.unpacking', 'Unpacking the repack… ({done}/{total} files)', { done: formatNumber(p.done), total: formatNumber(p.total) }))}</p>` : '';
  // Since 2.8 the server comes without game data: the launcher downloads it, then prepares it from the player's game.
  const offer = App.state.feed?.repack;
  if (!info.installed) return installTail(info, directInstallCard(working, p));
  const source = loc(server.repackSource) || t('import.sourceDefault', 'the latest release of the CoA repack by Jealous (Proton link on Discord, #js-3067-server)');
  const repack = `<section class="panel" id="srv-repack"><header><h2>${icon('download')}${esc(t('server.repack', 'Server (repack)'))}</h2>${info.details?.release ? `<code>${esc(info.details.release)}</code>` : ''}</header>
    <p class="muted">${esc(info.installed ? (App.state.config.hasUpdates ? t('update.installedHint', 'Updates of the core, the bots and the addon come from the launcher in one click, with a backup: the card on the home page tells when one is out.') : t('import.installedHint', 'To move to a newer repack, import its zip: it goes into a new folder and this one stays as it is.')) : t('import.hint', 'Download {source}, then show the zip here: the launcher checks it, unpacks it and installs the bots.', { source }))}</p>
    <div class="folder-line">${icon('folder')}<span>${esc(info.path || t('server.noFolder', 'No folder chosen yet'))}</span><button class="button ghost small" data-action="server-choose">${esc(info.path ? t('common.change', 'Change') : t('server.chooseFolder', 'Choose a folder'))}</button>${info.path ? `<button class="icon-button" data-action="server-folder" title="${esc(t('play.openFolder', 'Open the folder'))}">${icon('external')}</button>` : ''}</div>
    ${working || `${!info.installed && info.bots ? `<label class="check with-bots"><input type="checkbox" id="with-bots" ${App.state.withBots === false ? '' : 'checked'}><span>${esc(t('server.withBots', 'Also install {name} (recommended)', { name: info.bots.name }))}</span></label>` : ''}
    <div class="button-row">${info.installed && App.state.config.hasUpdates ? `<button class="button primary" data-action="update-check">${icon('refresh')}${esc(t('update.check', 'Check for an update'))}</button>` : ''}${info.installed ? `<button class="button ghost" data-action="server-repair">${icon('shield')}${esc(t('play.repair', 'Scan and repair'))}</button>` : ''}</div>`}
  </section>`;
  return installTail(info, repack);
}

function directInstallCard(working, p) {
  //By leewheel 2026-11-05 老大要求：删除"安装服务器"和"我已经有服务器文件夹"两个按钮，
  // 发布版只从百度网盘提供完整整合包；仅在玩家还没选游戏文件夹时保留"选择游戏文件夹"。
  const gameOk = !!App.state.client?.path;
  const downloading = p?.phase === 'download' ? `<p class="muted small">${esc(t('install.downloading', 'Downloading the server… {done} / {total}', { done: formatBytes(p.done), total: formatBytes(p.total) }))}</p><button class="button ghost small" data-action="install-cancel">${icon('pause')}${esc(t('play.pause', 'Pause'))}</button>` : '';
  return `<section class="panel" id="srv-repack"><header><h2>${icon('download')}${esc(t('install.title', 'Install the server'))}</h2></header>
    <p class="muted">请从百度网盘下载完整整合包，解压后请保持 Client 与 Server 两个文件夹原样。</p>
    ${working ? (downloading || working) : `${gameOk ? '' : `<p class="status-line warn">${icon('warning')}${esc(t('setup.gameFirst', 'Choose your game folder first.'))}</p><div class="button-row"><button class="button primary" data-action="client-locate">${icon('folder')}${esc(t('setup.pickGame', 'Choose the game folder'))}</button></div>`}`}
  </section>`;
  //End By leewheel
}

function installTail(info, repack) {
  const b = info.bots;
  const botsProgress = App.state.botsProgress || {};
  const botsBusy = BUSY.includes(botsProgress.phase) || b?.installing;
  const botsCheck = App.state.botsCheck;
  //By leewheel 2026年11月5日 老大要求：机器人帮助从首页挪到“检查”页“机器人”标题后面，内容内嵌（离线可看）
  const bots = b ? `<section class="panel" id="srv-bots"><header><h2>${icon('bot')}${esc(b.name)}<button class="link-button bot-help-link" data-action="bots-help">${icon('book')}${esc(t('bots.help', '帮助'))}</button></h2>${b.installed ? `<code>${esc(b.version || '?')}</code>` : ''}</header>
    <p class="muted">${esc(loc(b.description))}</p>
    <div class="state-line">${b.installed ? `<span class="pill ok">${icon('check')}${esc(t('bots.installed', 'Installed'))}</span>${b.builtFor ? `<span class="pill">${esc(t('bots.builtFor', 'for {release}', { release: b.builtFor }))}</span>` : ''}` : `<span class="pill">${esc(t('bots.notInstalled', 'Not installed'))}</span>`}${botsCheck?.needsUpdate && !App.state.config.hasUpdates ? `<span class="pill warn">${esc(t('bots.update', 'Update {version}: {size}', { version: botsCheck.version, size: formatBytes(botsCheck.bytes) }))}</span>` : ''}</div>
    ${App.state.botsError && !b.installed && !botsBusy ? `<div class="conf-warn">${icon('warning')}<span>${esc(t('bots.failed', 'The bots were not installed: {reason}', { reason: App.state.botsError }))}</span></div>` : ''}
    ${botsBusy ? `<p class="muted small">${esc(BUSY.includes(botsProgress.phase) ? progressText(botsProgress) : t('bots.installing', 'The bot installer is preparing the database…'))}</p>` : ''}
    ${b.installed && App.state.config.hasUpdates ? `<p class="muted small">${icon('info')}${esc(t('bots.withUpdates', 'The bots are updated with the server (core, bots and addon in one update).'))}</p>` : `<div class="button-row"><button class="button ${b.installed && !botsCheck?.needsUpdate ? 'ghost' : 'primary'}" data-action="bots-install" ${info.installed && !botsBusy ? '' : 'disabled'}>${icon('download')}${esc(b.installed ? t('bots.reinstall', 'Update / repair the bots') : t('bots.install', 'Install the bots'))}</button>${b.installed ? `<button class="button ghost" data-action="bots-check" ${botsBusy ? 'disabled' : ''}>${icon('refresh')}${esc(t('play.check', 'Check for updates'))}</button>` : ''}</div>`}
    ${!info.installed ? `<p class="muted small">${icon('info')}${esc(t('bots.needsServer', 'Install the server first: the bots go on top of it.'))}</p>` : ''}
    ${App.state.upgradeLog.length && !App.state.upgradeRunning && App.state.srvTab === 'install' ? `<pre class="log" id="job-log">${esc(App.state.upgradeLog.join('\n'))}</pre>` : ''}
  </section>` : '';
  return `<div class="grid-2">${repack}${bots}</div>${info.installed ? `<div class="grid-2 bring-players">${bringPlayersView()}</div>` : ''}`;
}

function installView(info) {
  const progress = info.progress || {};
  const busy = BUSY.includes(progress.phase);
  const check = App.state.serverCheck;
  const bar = busy ? progressBar(progress) : null;
  if (!info.updatesEnabled) return importView(info);
  const repack = `<section class="panel" id="srv-repack"><header><h2>${icon('download')}${esc(t('server.repack', 'Server (repack)'))}</h2>${info.version ? `<code>${esc(info.version)}</code>` : ''}</header>
    <p class="muted">${esc(t('server.repackHint', 'The server files come from a signed release, like the game. Your database and your settings are never overwritten by an update.'))}</p>
    <div class="folder-line">${icon('folder')}<span>${esc(info.path || t('server.noFolder', 'No folder chosen yet'))}</span><button class="button ghost small" data-action="server-choose">${esc(info.path ? t('common.change', 'Change') : t('server.chooseFolder', 'Choose a folder'))}</button>${info.path ? `<button class="icon-button" data-action="server-folder" title="${esc(t('play.openFolder', 'Open the folder'))}">${icon('external')}</button>` : ''}</div>
    ${busy ? `<div class="hero-progress">${bar.html}<span>${bar.pct === null ? '' : `${bar.pct}%`}</span></div><p class="muted small">${esc(progressText(progress))}</p><button class="button ghost small" data-action="server-pause">${icon('pause')}${esc(t('play.pause', 'Pause'))}</button>`
      : `${!info.installed && info.bots ? `<label class="check with-bots"><input type="checkbox" id="with-bots" ${App.state.withBots === false ? '' : 'checked'}><span>${esc(t('server.withBots', 'Also install {name} (recommended)', { name: info.bots.name }))}</span></label>` : ''}<div class="state-line">${check ? (check.needsUpdate ? `<span class="pill warn">${esc(t('server.updateAvailable', 'Update {version}: {files} files, {size}', { version: check.version, files: formatNumber(check.files), size: formatBytes(check.bytes) }))}</span>` : check.ahead ? `<span class="pill info">${esc(t('server.ahead', 'Test release {version} kept (newer than stable)', { version: check.ahead }))}</span>` : `<span class="pill ok">${icon('check')}${esc(t('server.upToDate', 'Up to date'))}</span>`) : ''}${progress.phase === 'error' ? `<span class="pill bad">${esc(translateError(progress.message || ''))}</span>` : ''}</div>
      <div class="button-row"><button class="button ${!info.installed || check?.needsUpdate ? 'primary' : 'ghost'}" data-action="server-update" ${info.updatesEnabled && info.path ? '' : 'disabled'}>${icon('download')}${esc(info.installed ? t('server.update', 'Update') : t('server.install', 'Install the server'))}</button><button class="button ghost" data-action="server-check" ${info.updatesEnabled && info.installed ? '' : 'disabled'}>${icon('refresh')}${esc(t('play.check', 'Check for updates'))}</button><button class="button ghost" data-action="server-repair" ${info.installed ? '' : 'disabled'}>${icon('shield')}${esc(t('play.repair', 'Scan and repair'))}</button></div>`}
  </section>`;

  return installTail(info, repack);
}

// ---------------------------------------------------------------- backups
async function loadBackups() {
  App.api.updateUndoInfo().then(info => { App.state.undoInfo = info; App.refresh('server'); }).catch(() => {});
  try { App.state.backups = await App.api.backups(); }
  catch (error) { App.state.backups = { error: translateError(error.message) }; }
  App.refresh('server');
}

function backupsView() {
  const backups = App.state.backups;
  if (!backups) return skeleton(4);
  if (backups.error) return emptyState('warning', t('backup.error', 'Backups are unavailable'), backups.error);
  const task = App.state.task && ['backup', 'restore'].includes(App.state.task.phase) ? `<div class="task-line">${icon('refresh')}<span>${esc(taskText(App.state.task))}</span></div>` : '';
  // The last CoA Bots update can be undone from here too (not only after an error).
  const undo = App.state.undoInfo?.available ? `<section class="panel undo-panel"><header><h2>${icon('refresh')}${esc(t('update.undoLastTitle', 'Undo the last update'))}</h2><button class="button ghost small" data-action="update-undo">${icon('refresh')}${esc(t('update.undo', 'Undo the update'))}</button></header><p class="muted">${esc(t('update.undoLastText', 'Puts the server back exactly as it was before the CoA Bots {version} update of {at} (database and files). What was played since is kept aside in its backup.', { version: App.state.undoInfo.version, at: App.state.undoInfo.at }))}</p></section>` : '';
  return `${undo}<section class="panel"><header><h2>${icon('database')}${esc(t('backup.title', 'Database backups'))}</h2><div class="button-row"><button class="button ghost small" data-action="backup-folder">${icon('folder')}${esc(t('backup.folder', 'Folder'))}</button><button class="button primary small" data-action="backup-create">${icon('download')}${esc(t('backup.now', 'Back up now'))}</button></div></header>
    <p class="muted">${esc(t('backup.hint', 'Accounts, characters and bots, compressed, in the Backups folder of the server. One is also made before every restore and every new version.'))}</p>
    <label class="check"><input type="checkbox" id="backup-world"><span>${esc(t('backup.world', 'Also the world database (large, only if you changed it)'))}</span></label>
    <div class="lighten"><div><strong>${esc(t('ach.title', 'Lighter database: achievements of the bots'))}</strong><small>${esc(App.state.achSize ? t('ach.size', 'Now {mb} MB in the achievement progress table.', { mb: App.state.achSize.reduce((sum, item) => sum + item.mb, 0) }) : t('ach.hint', 'Older versions of the bots wrote millions of achievement rows nobody reads. The rows of the random bots are deleted (a backup first); yours stay.'))}</small></div><button class="button ghost small" data-action="ach-clean">${icon('trash')}${esc(t('ach.button', 'Clean'))}</button></div>
    <!-- By leewheel 2026年11月7日 老大要求取消自动每日备份：此处不再提供「每天自动备份」开关，备份只能手动点「立即备份」。 -->
    ${task}
    ${backups.length ? `<div class="backup-list">${backups.map(item => `<div class="backup"><div><strong>${esc(formatDate(item.createdAt, true))}</strong><small>${esc(item.databases.map(name => name.replace('acore_', '')).join(', '))} · ${esc(formatBytes(item.size))}${item.reason === 'automatic' ? ` · ${esc(t('backup.auto', 'automatic'))}` : ''}${item.label ? ` · ${esc(item.label)}` : ''}</small></div><button class="button ghost small" data-action="backup-restore" data-name="${esc(item.name)}">${esc(t('common.restore', 'Restore'))}</button><button class="icon-button" data-action="backup-remove" data-name="${esc(item.name)}" title="${esc(t('common.remove', 'Remove'))}">${icon('close')}</button></div>`).join('')}</div>` : emptyState('database', t('backup.none', 'No backup yet'), t('backup.noneHint', 'Make one before changing anything important.'))}
  </section>`;
}

// ---------------------------------------------------------------- new version
async function loadUpgrade() {
  try {
    const [prepared, state] = await Promise.all([App.api.prepareUpgrade(), App.api.upgradeState()]);
    App.state.upgrade = prepared;
    App.state.upgradeRunning = state.running;
    if (state.log?.length) App.state.upgradeLog = state.log;
    if (!App.state.upgradeFolder) App.state.upgradeFolder = prepared.suggested;
  } catch (error) { App.state.upgrade = { error: translateError(error.message) }; }
  App.refresh('server');
}

function stepper() {
  const s = App.state;
  const done = s.upgradeStep === 'done';
  const failed = s.upgradeStep === 'failed';
  const steps = UPGRADE_STEPS.filter(([id]) => id !== 'bots' || s.server?.bots);
  const index = steps.findIndex(([id]) => id === (failed ? s.upgradeLastStep : s.upgradeStep));
  return `<ol class="stepper"${done || failed ? ` data-end="${done ? 'done' : 'failed'}"` : ''}>${steps.map(([, key, fallback], i) => `<li class="${done || i < index ? 'done' : i === index ? (failed ? 'failed' : 'active') : ''}"><i>${done || i < index ? icon('check') : i + 1}</i><span>${esc(t(key, fallback))}</span></li>`).join('')}</ol>`;
}

function upgradeView() {
  const s = App.state;
  const data = s.upgrade;
  if (!data) return skeleton(6);
  if (data.error) return emptyState('warning', t('upgrade.error', 'This panel is unavailable'), data.error);
  const release = data.release;
  const same = release?.version && data.current?.installed === release.version;
  const running = s.upgradeRunning;
  const wizard = `<section class="panel"><header><h2>${icon('refresh')}${esc(t('upgrade.title', 'Move to a new version'))}</h2></header>
    ${release?.error ? `<span class="pill bad">${esc(release.error)}</span>` : release?.version ? `<div class="state-line"><span class="pill ${same ? 'ok' : 'warn'}">${esc(same ? t('upgrade.latest', 'Latest version: {version}', { version: release.version }) : t('upgrade.new', 'New version {version} · {size}', { version: release.version, size: formatBytes(release.bytes) }))}</span>${data.botsRelease?.version ? `<span class="pill">${icon('bot')}${esc(data.botsRelease.version)}</span>` : ''}</div>` : `<p class="muted">${esc(t('upgrade.noRelease', 'No server release is published.'))}</p>`}
    <p class="muted">${esc(t('upgrade.how', 'The new version is installed in a folder of its own with a fresh database. The bots are put back, then your accounts, characters and bots are copied into it and your settings carried over. The current folder is not touched: it stays your way back.'))}</p>
    <div class="field"><span>${esc(t('upgrade.folder', 'Folder for the new version'))}</span><div class="field-inline"><input id="upgrade-folder" value="${esc(s.upgradeFolder || '')}" spellcheck="false"><button class="button ghost small" data-action="upgrade-pick">${icon('folder')}${esc(t('common.change', 'Change'))}</button></div></div>
    <label class="check"><input type="checkbox" id="upgrade-migrate" checked><span>${esc(t('upgrade.migrate', 'Copy accounts and characters'))}</span></label>
    ${s.server?.bots ? `<label class="check"><input type="checkbox" id="upgrade-bots" checked><span>${esc(t('upgrade.bots', 'Put the bots back and copy their data'))}</span></label>` : ''}
    <div class="button-row"><button class="button primary" data-action="upgrade-run" ${running || !release?.version || same ? 'disabled' : ''}>${icon('play')}${esc(t('upgrade.start', 'Start'))}</button>${running ? `<button class="button ghost" data-action="upgrade-cancel">${esc(t('common.cancel', 'Cancel'))}</button>` : ''}</div>
    ${s.upgradeStep && !['idle', 'check', 'migrate-only'].includes(s.upgradeStep) ? stepper() : ''}
    ${data.previous ? `<div class="line-action">${icon('refresh')}<span>${esc(t('upgrade.previous', 'Previous version kept in {path}', { path: data.previous.path }))}</span><button class="button ghost small" data-action="upgrade-revert" ${running ? 'disabled' : ''}>${esc(t('upgrade.revert', 'Go back to it'))}</button></div>` : ''}
  </section>`;
  const log = s.upgradeLog.length ? `<section class="panel"><header><h2>${icon('book')}${esc(t('upgrade.log', 'Journal'))}</h2>${running ? `<span class="pill warn">${esc(t('upgrade.running', 'in progress…'))}</span>` : ''}</header><pre class="log" id="upgrade-log">${esc(s.upgradeLog.join('\n'))}</pre></section>` : '';
  return `<div class="grid-2"><div class="stack">${wizard}${log}</div><div class="stack">${bringPlayersView()}</div></div>`;
}

// Bring the accounts, characters and bots of another repack into this server (in the Installation tab).
function bringPlayersView() {
  const s = App.state;
  const running = s.upgradeRunning;
  const old = s.oldRepack;
  const check = s.oldCheck;
  return `<section class="panel"><header><h2>${icon('user')}${esc(t('import.title', 'Bring players over from another repack'))}</h2></header>
    <p class="muted">${esc(t('bring.hint', 'A repack installed by hand? Copy its accounts, characters and bots into this server. The other folder is only read.'))}</p>
    <div class="button-row"><button class="button ghost" data-action="import-pick" ${running ? 'disabled' : ''}>${icon('folder')}${esc(old ? t('common.change', 'Change') : t('import.choose', 'Choose the old repack'))}</button></div>
    ${old ? `<p class="folder-line">${icon('folder')}<span>${esc(old.path)}</span>${old.repack ? `<code>${esc(old.release || '?')}</code>` : `<span class="pill bad">${esc(t('import.notRepack', 'Not a repack folder'))}</span>`}</p>
      ${check ? `<div class="facts-box">${check.old ? `<span>${esc(t('import.old', 'Old: {accounts} accounts, {characters} characters', check.old))}</span>` : ''}${check.new ? `<span>${esc(t('import.here', 'Here: {accounts} accounts, {characters} characters', check.new))}</span>` : ''}${check.clashes ? `<span class="pill bad">${esc(t('import.clashes', 'Some accounts exist in both: see the log.'))}</span>` : ''}</div>` : ''}
      <div class="button-row"><button class="button ghost" data-action="import-check" ${old.repack && !running ? '' : 'disabled'}>${icon('search')}${esc(t('import.check', 'Check (changes nothing)'))}</button><button class="button primary" data-action="import-run" ${old.repack && check && !check.clashes && !running ? '' : 'disabled'}>${esc(t('import.run', 'Copy into this server'))}</button></div>` : ''}
  </section>`;
}

function appendLog(line) {
  const s = App.state;
  s.upgradeLog.push(line);
  if (s.upgradeLog.length > 400) s.upgradeLog.shift();
  const pre = $('#upgrade-log') || $('#job-log');
  if (pre) { pre.textContent = s.upgradeLog.join('\n'); pre.scrollTop = pre.scrollHeight; }
}

// ---------------------------------------------------------------- bot settings
async function loadConf() {
  App.state.confIndex = null;
  if (!App.state.realms && typeof loadRealms === 'function') loadRealms();
  try { App.state.conf = await App.api.serverSettings(confRealm()); }
  catch (error) { App.state.conf = { error: translateError(error.message) }; }
  //By leewheel 2026-11-03 国度页"设置"按钮上的数字＝这个国度单独改过的项，这里把明细读回来
  App.state.realmChanges = null;
  const realm = confRealm();
  if (realm && App.api.realmChanged) {
    App.api.realmChanged(realm)
      .then(changes => { App.state.realmChanges = changes; if (App.state.tab === 'server') App.refresh('server'); })
      .catch(() => {});
  }
  App.refresh('server');
}

// The realm the settings page works on: '' is Conquest of Azeroth (the files of the repack).
const confRealm = () => (App.state.confRealm && App.state.confRealm !== 'coa' ? App.state.confRealm : '');

function confValue(setting) {
  const pending = App.state.pending[pendingKey(setting.file, setting.key)];
  return pending !== undefined ? pending.value : setting.value;
}

// Solo self-found: the module turns the level brackets and the random levels off, the bots only level up by playing.
function selfFoundOn() {
  const setting = App.state.conf?.settings.find(item => item.key === 'AiPlayerbot.CoaSelfFound');
  return !!setting && String(confValue(setting)).trim() === '1';
}

//By leewheel 20261201 前置条件（catalog 里的 offWhen）：另一个设置处于这些值时，这一项不生效。
// 命中就整行灰掉（hideOff 的直接藏起来），玩家照样看得到当前值，但知道现在改它没用。
// 鲜活世界里 172 项都挂了这种规则，不处理的话界面上一堆“能改但改了没用”的开关。
function settingOff(setting) {
  const rule = setting.offWhen;
  if (!rule) return false;
  const other = App.state.conf?.settings.find(item => item.key === rule.key);
  if (!other) return false;
  return rule.values.includes(String(confValue(other)).trim());
}

function warnings(key) {
  const conf = App.state.conf;
  const levelsOff = conf.settings.find(item => item.key === key);
  if (selfFoundOn() && levelsOff?.group === 'levels' && !levelsOff.selfFoundOk) return [];
  return (conf.overrides || []).filter(rule => rule.warn.includes(key) && Object.entries(rule.if).every(([name, value]) => {
    const setting = conf.settings.find(item => item.key === name);
    return setting && String(confValue(setting)).trim() === value;
  })).map(rule => loc(rule.text));
}

function control(setting) {
  const value = confValue(setting);
  const attrs = `data-conf-file="${esc(setting.file)}" data-conf-key="${esc(setting.key)}" data-conf-kind="${esc(setting.kind)}"${setting.origin === 'mode' ? ' disabled' : ''}`;
  if (setting.kind === 'bool') return `<label class="switch"><input type="checkbox" ${attrs} ${String(value).trim() === '1' ? 'checked' : ''}><span></span></label>`;
  if (setting.kind === 'choice') {
    // 1.0 in a .conf is the choice 1; a value set by hand that is not in the list stays shown as it is.
    const current = String(value).trim();
    const same = choice => String(choice.value) === current || (current !== '' && !Number.isNaN(Number(current)) && Number(choice.value) === Number(current));
    const extra = current && !setting.choices.some(same) ? `<option value="${esc(current)}" selected>${esc(current)}</option>` : '';
    return `<select ${attrs}>${setting.choices.map(choice => `<option value="${esc(choice.value)}" ${same(choice) ? 'selected' : ''}>${esc(loc(choice.label))}</option>`).join('')}${extra}</select>`;
  }
  //By leewheel 20261201 清单里带 slider 的整数项：用滑杆（带刻度），比数字框直观。
  // 手填的、不在刻度上的值仍退回数字框，绝不让界面显示一个它其实改不了的值。
  const slider = setting.slider;
  if (slider) {
    const number = Number(String(value).trim());
    if (Number.isInteger(number) && number >= setting.min && number <= setting.max && (number - setting.min) % slider.step === 0) {
      const list = `marks-${String(setting.key).replace(/[^A-Za-z0-9]/g, '-')}`;
      const unit = slider.unit ? ` ${slider.unit}` : '';
      return `<span class="conf-range"><input type="range" min="${setting.min}" max="${setting.max}" step="${slider.step}" value="${number}" list="${list}" ${attrs}><output>${number}${esc(unit)}</output><datalist id="${list}">${slider.marks.map(mark => `<option value="${mark}" label="${mark}${esc(unit)}"></option>`).join('')}</datalist>${slider.marks.length ? `<span class="conf-marks">${slider.marks.map(mark => `<small style="left:${((mark - setting.min) / (setting.max - setting.min)) * 100}%">${mark}${esc(unit)}</small>`).join('')}</span>` : ''}</span>`;
    }
  }
  if (setting.kind === 'int' || setting.kind === 'float') return `<input class="num-input" type="number" ${setting.kind === 'float' ? 'step="any"' : 'step="1"'} value="${esc(value)}" ${attrs}>`;
  //By leewheel 20261120 时段起点（HH:MM）：合法值用原生时间选择器，玩家不用记格式；
  // 值不规范时退回文本框（否则 type=time 遇到非法字符串会显示成空白，看不出原值）
  if (setting.kind === 'time') {
    const clock = String(value).trim();
    const match = /^(\d{1,2}):(\d{2})$/.exec(clock);
    if (match && Number(match[1]) < 24 && Number(match[2]) < 60) {
      return `<input class="text-input" type="time" ${attrs} value="${esc(match[1].padStart(2, '0'))}:${esc(match[2])}">`;
    }
    return `<input class="text-input" type="text" maxlength="5" placeholder="06:00" value="${esc(clock)}" ${attrs}>`;
  }
  return `<input class="text-input" type="text" maxlength="400" value="${esc(value)}" ${attrs}>`;
}

// ---------------------------------------------------------------- modules
async function loadModules() {
  try { App.state.modules = await App.api.modulesStatus(); } catch (error) { App.state.modules = { error: translateError(error.message) }; }
  App.refresh('modules');
  if (!App.state.realms && typeof loadRealms === 'function') loadRealms();
}

// The Modules tab of the top bar (second, so nobody misses it). Read again at each visit.
App.pages.modules = {
  //By leewheel 2026-11-02 服务器信息还没读回来时先显示骨架，别闪一下"尚无服务器"
  render: () => `<div class="page classic"><div class="page-head"><p class="eyebrow">${esc(t('server.eyebrow', 'On this PC'))}</p><h1>${esc(t('tab.modules', 'Modules'))}</h1></div>${App.state.server?.path ? modulesView() : App.state.server ? emptyState('addons', t('modules.noServer', 'No server yet'), t('modules.noServerText', 'Install or choose your server first.')) : skeleton(4)}</div>`,
  mount() { if (!App.state.modulesFresh && App.state.server?.path) { App.state.modulesFresh = true; loadModules(); } },
};

// The base races by id; an added race is shown by its number.
function raceName(id) {
  const names = { 1: 'Human', 2: 'Orc', 3: 'Dwarf', 4: 'Night Elf', 5: 'Undead', 6: 'Tauren', 7: 'Gnome', 8: 'Troll', 10: 'Blood Elf', 11: 'Draenei' };
  return names[Number(id)] ? t(`race.${id}`, names[Number(id)]) : t('race.added', 'race {id}', { id });
}

// Who made the module, and a link to its source code.
function moduleCredit(id, author) {
  return `<p class="module-credit"><span>${esc(t('modules.by', 'By {author}', { author }))}</span><button class="link-button" data-action="source-link" data-id="${id}">${icon('external')}${esc(t('modules.source', 'Source code'))}</button></p>`;
}

function moduleSwitch(action, on, disabled) {
  return `<button class="switch ${on ? 'on' : ''}" data-action="${action}" data-on="${on ? '1' : '0'}" ${disabled ? 'disabled' : ''} role="switch" aria-checked="${on}"><span></span></button>`;
}

// The Enchanter NPC: shown only when this server actually has its module.
//By leewheel 2026-11-02 没装模块时不再显示"即将推出"的假卡片，直接不显示。
function mindCard(m) {
  if (!m || m.error) return '';
  const on = !!m.values.enable;
  const url = m.values.url || '';
  return `<section class="panel module-card">${moduleArt('bot')}<header><h2>${icon('cloud')}${esc(t('modules.mind', 'Language model'))}</h2>${on ? `<span class="pill on">${esc(t('modules.mindOn', 'In use'))}</span>` : ''}</header>
      <p class="muted">${esc(t('modules.mindText', 'The bots answer in their own words and read the world around them, through a language model running on your own PC (Ollama or another compatible server). Off by default: without it the bots still work.'))}</p>
      <div class="module-extra"><span>${esc(t('modules.mindUrl', 'Address of the model server:'))}</span><code>${esc(url || t('modules.mindUrlNone', 'not set'))}</code></div>
      <div class="module-extra"><span>${esc(t('modules.mindModel', 'Model:'))}</span><code>${esc(m.values.model || t('modules.mindUrlNone', 'not set'))}</code></div>
      <div class="button-row module-actions"><button class="button ghost small" data-action="mind-settings">${icon('settings')}${esc(t('modules.mindSettings', 'Set up the language model'))}</button></div></section>`;
}

// 语言模型设置页：只碰 playerbots.conf 里 AiPlayerbot.CoaMind.* 这 5 个键
async function mindDialog() {
  const data = await App.api.mindSettings();
  const v = data.values;
  const row = (label, help, control) => `<div class="ah-row"><div><strong>${esc(label)}</strong>${help ? `<small>${esc(help)}</small>` : ''}</div>${control}</div>`;
  dialog.open(`${dialog.header(t('modules.mind', 'Language model'), '')}<div class="dialog-content ah-settings">
    ${row(t('mind.enable', 'Use a language model'), t('mind.enableHint', 'When off, the bots keep using their written answers.'), `<label class="switch-check"><input type="checkbox" id="mind-enable" ${v.enable ? 'checked' : ''}></label>`)}
    ${row(t('mind.url', 'Address of the model server'), t('mind.urlHint', 'For Ollama on this PC: http://127.0.0.1:11434'), `<input type="text" id="mind-url" maxlength="200" value="${esc(v.url || '')}" placeholder="http://127.0.0.1:11434">`)}
    ${row(t('mind.model', 'Model name'), t('mind.modelHint', 'The name as it appears in the model server, for example gemma3n:e4b.'), `<input type="text" id="mind-model" maxlength="120" value="${esc(v.model || '')}" placeholder="gemma3n:e4b">`)}
    ${row(t('mind.keepAlive', 'Minutes before the model leaves memory'), t('mind.keepAliveHint', 'From 1 to 60. A longer time answers faster but keeps the memory busy.'), `<input type="number" id="mind-keepalive" min="1" max="60" step="1" value="${v.keepAlive}">`)}
    ${row(t('mind.timeout', 'Longest wait for an answer (ms)'), t('mind.timeoutHint', 'From 1000 to 30000. A slow PC needs a longer wait.'), `<input type="number" id="mind-timeout" min="1000" max="30000" step="500" value="${v.timeout}">`)}
  </div><footer class="dialog-foot"><button class="button ghost" data-action="dialog-close">${esc(t('common.cancel', 'Cancel'))}</button><button class="button primary" data-action="mind-save">${esc(t('common.save', 'Save'))}</button></footer>`, 'form');
}
App.actions['mind-save'] = button => guard(async () => {
  const result = await App.api.mindSave({ enable: $('#mind-enable').checked, url: $('#mind-url').value.trim(), model: $('#mind-model').value.trim(), keepAlive: Number($('#mind-keepalive').value), timeout: Number($('#mind-timeout').value) });
  dialog.close();
  toast(result.wasRunning ? t('mind.savedRunning', 'Settings saved: the running server keeps the old ones until it restarts.') : t('mind.saved', 'Settings saved: they apply at the next start of the server.'), 'success');
  App.state.server = await App.api.serverInfo().catch(() => App.state.server);
  App.refresh('server');
}, button);

function enchanterCard(e, running, stopFirst) {
  if (!e?.available) return '';
  const tiers = e.tiers;
  const costs = e.costs;
  const locked = running;
  const tierBox = tier => `<label class="tier-check"><input type="checkbox" data-enchanter-tier="${tier}" ${tiers.includes(tier) ? 'checked' : ''} ${locked || tier === '60' ? 'disabled' : ''}> ${esc(t('modules.enchanterTier', 'Level {n}', { n: tier }))}</label>`;
  const price = tier => `<label class="tier-price">${tier}<input type="number" min="0" max="100000" step="1" data-enchanter-cost="${tier}" value="${Number(costs[tier]) || 0}" ${locked ? 'disabled' : ''}><span>${esc(t('modules.enchanterGold', 'gold'))}</span></label>`;
  return `<section class="panel module-card">${moduleArt('enchanter')}<header><h2>${icon('star')}${esc(t('modules.enchanter', 'Enchanter NPC'))}</h2>${moduleSwitch('modules-enchanter', e.enabled, running)}</header>
      <p class="muted">${esc(t('modules.enchanterText', 'An NPC that applies enchantments to your gear. By default only enchantments up to level 60.'))}</p>
      <div class="module-extra"><span>${esc(t('modules.enchanterTiers', 'Highest enchantment level:'))}</span>${['60', '70', '80'].map(tierBox).join('')}</div>
      <div class="module-extra tier-prices"><span>${esc(t('modules.enchanterPrice', 'Price of one enchantment:'))}</span>${['60', '70', '80'].map(price).join('')}</div>
      <p class="small muted">${esc(t('modules.enchanterCounts', 'Level 60: 219 enchantments. Level 70: 55 more. Level 80: 81 more.'))}</p>
      <p class="module-note">${icon('info')}${esc(t('modules.enchanterSpawn', 'Ilyra Spellweave appears in the enchanting shop of each capital after the next server start. Game masters: .npc add 9785001 places her elsewhere.'))}</p>${stopFirst}
      <p class="module-credit long"><span>${esc(t('modules.enchanterCredit', "SquidBots module (AGPL) · idea from AzerothCore's mod-npc-enchanter (StygianTheBest)"))}</span><button class="link-button" data-action="source-link" data-id="enchanter">${icon('external')}${esc(t('modules.enchanterOriginal', 'Original module'))}</button></p>
    </section>`;
}

function modulesView() {
  const m = App.state.modules;
  if (!m) return skeleton(4);
  if (m.error) return emptyState('warning', t('modules.error', 'The modules cannot be read'), m.error);
  // A realm picked above the modules: its own view (realms.js).
  const modRealm = App.state.modRealm && App.state.modRealm !== 'coa' && createdRealms().some(realm => realm.key === App.state.modRealm) ? App.state.modRealm : '';
  if (modRealm) return modulesRealmHead(modRealm) + realmModulesView(modRealm);
  const r = m.multirace;
  const stopFirst = m.worldRunning ? `<p class="module-note">${icon('info')}${esc(t('modules.stopFirst', 'Stop the server to switch a module: it is read when the server starts.'))}</p>` : '';
  const facts = [
    [r.core, r.core ? t('modules.coreYes', 'The core of this server knows the added races.') : t('modules.coreNo', 'The core of this server does not have the added races yet: a CoA Bots update will bring it.')],
    [r.dbc >= r.dbcNeeded, t('modules.dbc', 'Race data: {n} of {need} files in Data\\dbc_races.', { n: r.dbc, need: r.dbcNeeded })],
  ];
  const client = { yes: t('modules.clientYes', 'Your game has the race patch.'), partial: t('modules.clientPartial', 'Your game has only part of the race patch.'), no: t('modules.clientNo', 'Your game does not have the race patch.'), disabled: t('modules.clientDisabled', 'The race patch of your game is switched off (.disabled).'), unknown: t('modules.clientUnknown', 'Game folder not chosen yet (SquidBots addon card).') }[r.client.state];
  const clientAction = r.client.state === 'disabled' ? `<button class="button ghost small" data-action="modules-client" data-on="1">${esc(t('modules.clientOn', 'Switch it back on'))}</button>`
    : ['yes', 'partial'].includes(r.client.state) ? `<button class="button ghost small" data-action="modules-client" data-on="0">${esc(t('modules.clientOff', 'Switch it off in my game'))}</button>` : '';
  // Where to get the patched client (link of the signed feed).
  const getClient = App.state.feed?.clientRaces && r.client.state !== 'yes' ? `<button class="button ghost small" data-action="feed-open" data-kind="clientRaces">${icon('download')}${esc(t('modules.getClient', 'Get the patched client'))}</button>` : '';
  return `${modulesRealmHead('coa')}<div class="grid-2 modules">
    <section class="panel module-card">${moduleArt('squidbots')}<header><h2>${icon('bot')}SquidBots</h2>${moduleSwitch('modules-squidbots', m.squidbots.enabled, m.worldRunning || !m.squidbots.installed)}</header>
      <p class="muted">${esc(t('modules.squidbotsText', 'The random bots and the group AI. Off, the server starts without them (your own characters are not changed).'))}</p>
      ${m.squidbots.installed ? '' : `<p class="small">${esc(t('modules.squidbotsMissing', 'CoA Bots is not installed in this server.'))}</p>`}${stopFirst}
      ${moduleCredit('squidbots', 'SquidBots (Zyth45)')}
    </section>
    ${App.state.config.hasMultirace ? `<section class="panel module-card"><header><h2>${icon('user')}Multirace</h2>${moduleSwitch('modules-multirace', r.enabled, m.worldRunning || (!r.enabled && (!r.core || r.dbc < r.dbcNeeded)))}</header>
      <p class="muted">${esc(t('modules.multiraceText', 'More playable races. Every player then needs the patched game client: a game without it crashes when it meets a character or a bot of an added race.'))}</p>
      <ul class="module-facts">${facts.map(([ok, text]) => `<li class="${ok ? 'ok' : 'bad'}">${icon(ok ? 'check' : 'warning')}<span>${esc(text)}</span></li>`).join('')}<li class="${r.client.state === 'yes' ? 'ok' : 'warn'}">${icon(r.client.state === 'yes' ? 'check' : 'info')}<span>${esc(client)}</span></li></ul>${clientAction || getClient ? `<div class="button-row module-actions">${clientAction}${getClient}</div>` : ''}
      <p class="small">${esc(r.enabled ? (r.bots ? t('modules.multiraceOnBots', 'On, bots included.') : t('modules.multiraceOn', 'On, players only.')) : t('modules.multiraceOff', 'Off.'))}</p>${stopFirst}
      ${moduleCredit('multirace', 'Ilusixn')}
    </section>` : ''}
    <section class="panel module-card ${m.ahbot.available ? '' : 'soon'}">${moduleArt('ahbot')}<header><h2>${icon('coin')}${esc(t('modules.ahbot', 'Auction house'))}</h2>${moduleSwitch('modules-ahbot', m.ahbot.enabled, m.worldRunning || !m.ahbot.available)}</header>
      <p class="muted">${esc(t('modules.ahbotText2', 'Gavelgrin, an auctioneer with its own account, keeps about 3000 auctions of items you can get in game (up to level 60, nothing from TBC or WotLK) and buys what players sell. Its account is never removed when the bots are recreated.'))}</p>
      ${m.ahbot.available ? '' : ''}${m.ahbot.available ? stopFirst : ''}
      ${m.ahbot.available ? `<div class="button-row module-actions"><button class="button ghost small" data-action="ahbot-settings">${icon('settings')}${esc(t('ah.settings', 'Settings'))}</button><button class="button ghost small" data-action="modules-ahbot-empty" ${m.worldRunning ? '' : `disabled title="${esc(t('modules.ahbotEmptyStopped', 'Start the server to empty the auction house.'))}"`}>${icon('trash')}${esc(t('modules.ahbotEmpty', 'Empty the auction house'))}</button>${m.worldRunning ? '' : `<small class="muted">${esc(t('modules.ahbotEmptyStopped', 'Start the server to empty the auction house.'))}</small>`}</div>` : ''}
      ${moduleCredit('ahbot', 'Nathan Handley')}
    </section>
    ${m.dungeonclear?.available ? `<section class="panel module-card">${moduleArt('dungeonclear')}<header><h2>${icon('shield')}Dungeon Clear</h2>${moduleSwitch('modules-dungeon', m.dungeonclear.enabled, m.worldRunning)}</header>
      <p class="muted">${esc(t('modules.dungeonText', 'The bots of your group clear the dungeon on their own: start it from the SquidBots Lite addon, they pull, fight and loot room after room.'))}</p>
      <div class="module-extra"><span class="pill warn">${esc(t('modules.experimental', 'Experimental'))}</span><span>${esc(t('modules.raidWithBots', 'Raids too: start it the same way in a raid with your bots. Boss health counts a bot as 0.3 of a player (Settings > Creature difficulty).'))}</span></div>
      ${stopFirst}
      <p class="module-credit long"><span>${esc(t('modules.dungeonCredit', 'SquidBots version (AGPL) · original module by Jared Wright'))}</span><span class="credit-links"><button class="link-button" data-action="source-link" data-id="dungeonclear">${icon('external')}${esc(t('modules.source', 'Source code'))}</button><button class="link-button" data-action="source-link" data-id="dungeonclearOriginal">${icon('external')}${esc(t('modules.enchanterOriginal', 'Original module'))}</button></span></p>
    </section>` : ''}
    ${enchanterCard(m.enchanter, m.worldRunning, stopFirst)}
    ${mindCard(m.mind)}
    <section class="panel module-card ${m.rotation?.available ? '' : 'soon'}">${moduleArt('rotation')}<header><h2>${icon('refresh')}${esc(t('modules.rotation', 'Rotation assistant'))}</h2>${moduleSwitch('modules-rotation', !!(m.rotation?.available && m.rotation.enabled), m.worldRunning || !m.rotation?.available)}</header>
      <p class="muted">${esc(t('modules.rotationText', 'One button that casts the next spell of your rotation for you.'))}</p>
      ${m.rotation?.available ? '' : ''}${m.rotation?.available ? stopFirst : ''}
      <p class="module-note">${icon('info')}${esc(t('modules.newModule', 'New module, not tried with the bots yet: feedback is welcome.'))}</p>
      ${moduleCredit('core', 'Conquest of Azeroth (core)')}
    </section>
    <section class="panel module-card ${m.manastorm?.available ? '' : 'soon'}">${moduleArt('manastorm')}<header><h2>${icon('play')}Manastorm Endless</h2>${moduleSwitch('modules-manastorm', !!m.manastorm?.enabled, m.worldRunning || !m.manastorm?.available)}</header>
      <p class="muted">${esc(t('modules.manastormText', 'Endless runs of Manastorm rooms, with its native window in game. Every player needs the updated client files of Manastorm.'))}</p>
      ${m.manastorm?.available ? '' : ''}${m.manastorm?.available ? stopFirst : ''}
      ${m.manastorm?.available && App.state.feed?.manastormClient ? `<div class="button-row module-actions"><button class="button ghost small" data-action="manastorm-files">${icon('download')}${esc(t('modules.manastormFiles', 'Client files'))}</button></div>` : ''}
      <p class="module-note">${icon('info')}${esc(t('modules.newModule', 'New module, not tried with the bots yet: feedback is welcome.'))}</p>
      ${moduleCredit('core', 'Conquest of Azeroth (core)')}
    </section>
  </div>
  <p class="modules-foot">${esc(t('modules.foot', 'SquidBots Server is open source.'))} <button class="link-button" data-action="source-link" data-id="launcher">${icon('external')}${esc(t('modules.source', 'Source code'))}</button></p>`;
}

// What the PC can carry: a world ≈ 4.5 GB plus 7 MB a bot (measured), Windows and the game ≈ 4 GB more.
function ramAdvice(conf) {
  const total = conf.memory?.totalMb;
  if (!total) return '';
  const gb = mb => (mb / 1024).toFixed(mb < 10240 ? 1 : 0);
  const advised = Math.max(0, Math.min(3000, Math.floor((total - 4500 - 4000) / 7 / 50) * 50));
  const set = Number(conf.settings.find(setting => setting.key === 'AiPlayerbot.MaxRandomBots')?.value);
  const tooMany = Number.isFinite(set) && set > advised;
  const details = `${t('conf.ramPc', 'This PC: {total} GB of memory ({free} GB free now). The server needs 8 GB at least, 16 GB advised.', { total: gb(total), free: gb(conf.memory.freeMb) })} ${advised ? t('conf.ramAdvice', 'Advised: up to {n} bots for the CoA world alone (a world takes about 4.5 GB plus 7 MB a bot; each extra realm takes 4.5 GB more).', { n: advised }) : t('conf.ramLow', 'This PC has little memory for a server with bots: keep the bots low (100 or fewer) and close other programs.')}`;
  const line = advised ? t('conf.ramShort', 'This PC: {total} GB · up to {n} bots advised', { total: gb(total), n: advised }) : t('conf.ramShortLow', 'This PC: {total} GB · keep the bots low (100 or fewer)', { total: gb(total) });
  return `<p class="ram-line${tooMany ? ' warn' : ''}" title="${esc(details)}">${icon(tooMany ? 'warning' : 'info')}<span>${esc(line)}</span>${tooMany ? `<strong>${esc(t('conf.ramTooMany', 'The {n} bots set now are more than this PC advises: the world may lag or stop.', { n: set }))}</strong>` : ''}</p>`;
}

// A bot keeps its level for life: the Fresh world settings only show on a world whose random bots are made again.
function freshWorldRow(conf) {
  const realm = conf.realm?.key || '';
  const info = App.state.server || {};
  if (!conf.recipes.some(recipe => recipe.fresh) || (!realm && !(info.bots?.installed && info.canPurgeBots))) return '';
  return `<button class="link-button fresh-link" data-action="fresh-world" title="${esc(t('fresh.hint', 'Bots keep their level for life: on a world already full, the Fresh world settings change nothing you can see. This does it all: the settings, then every random bot made again at level 1.'))}">${icon('refresh')}${esc(t('fresh.link', 'Also remake the bots already there…'))}</button>`;
}

function freshWorldDialog(current, title, steps) {
  return new Promise(resolve => {
    const rates = [...new Set(['1', '1.5', '2', '3', '5', String(current || '1')])].sort((a, b) => Number(a) - Number(b));
    dialog.open(`${dialog.header(title || t('fresh.title', 'Start from a fresh world'))}<div class="dialog-content">
      <p>${esc(steps || t('fresh.steps', 'The launcher saves the Fresh world settings (bots start at level 1, no level brackets), stops the server, deletes the random bots and starts the server again: they are made again at level 1. A few minutes.'))}</p>
      <p class="bad"><strong>${esc(t('fresh.purgeWarning', 'All random bots will be deleted and recreated at level 1. Your own characters and their alts are kept. This cannot be undone (a backup is made first).'))}</strong></p>
      <label class="field"><span>${esc(t('fresh.xp', 'Bot experience speed'))}</span><select id="fresh-xp">${rates.map(rate => `<option value="${esc(rate)}" ${rate === String(current || '1') ? 'selected' : ''}>× ${esc(rate)}${rate === '3' ? ` (${esc(t('fresh.xpAdvised', 'advised'))})` : ''}</option>`).join('')}</select><small>${esc(t('fresh.xpHint', 'At × 1, 500 bots take weeks to leave the starting zones; × 3 or × 5 makes it a few days.'))}</small></label>
    </div><footer class="dialog-foot"><button class="button ghost" data-choice="no">${esc(t('common.cancel', 'Cancel'))}</button><button class="button ghost" data-choice="settings">${esc(t('fresh.settingsOnly', 'Settings only'))}</button><button class="button danger" data-choice="yes">${icon('refresh')}${esc(t('fresh.go', 'Remake the world'))}</button></footer>`);
    const element = $('#dialog');
    const done = value => { element.removeEventListener('click', onClick); element.removeEventListener('close', onClose); dialog.close(); resolve(value); };
    const onClick = event => { const choice = event.target.closest('[data-choice]')?.dataset.choice; if (choice) done(choice === 'no' ? null : { xp: $('#fresh-xp').value, settingsOnly: choice === 'settings' }); };
    const onClose = () => { if (!element.open) done(null); };
    element.addEventListener('click', onClick);
    element.addEventListener('close', onClose, { once: true });
  });
}

//By leewheel 2026年11月8日 机器人名字前缀：存 acore_world.coa_bot_settings.name_prefix，
// 核心启动时读一次并统一给已有机器人改名 —— 所以改完必须重启服务器才生效。
// 数据库没启动时这里必须显眼地拦住玩家，不能让他以为改成功了。
async function loadBotPrefix() {
  try { App.state.botPrefix = await App.api.botsPrefix(); }
  catch (error) { App.state.botPrefix = { ok: false, reason: 'db-down', message: String(error?.message || error) }; }
  return App.state.botPrefix;
}

function botPrefixView(state) {
  const ready = state?.ok === true;
  const current = ready ? String(state.prefix || '') : '';
  const reason = !state
    ? '正在读取当前前缀…'
    : state.reason === 'no-table'
      ? '数据库里还没有 coa_bot_settings 表：跑一次更新包（或重启一次服务器）就会自动建好。'
      : state.reason === 'no-server'
        ? '还没有设置服务器目录。'
        : state.reason === 'db-auth'
          ? '数据库连上了但账号密码不对 —— 检查 Server\\mysql\\admin-client.ini 与 worldserver.conf 里的用户名。'
          : state.reason === 'no-database'
            ? '连上了数据库，但里面没有 acore_world 库 —— 整合包没装完整，或连到了别的实例。'
            : state.reason === 'db-no-schema'
              ? '连上了数据库，但这次查询没选中库 —— 世界服的库名没读到（检查 Server\\configs\\worldserver.conf 的 WorldDatabaseInfo）。'
              : '数据库没有启动 —— 先启动服务器（或手动开 Server\\mysql），再回来改前缀。';
  const warn = !ready && state
    ? `<div class="conf-warn"><span>${icon('warning')}<strong>${esc(reason)}</strong>${state.message ? `<br><small class="muted">${esc(String(state.message).slice(0, 200))}</small>` : ''}</span><button class="button ghost small" data-action="bot-prefix-reload">${icon('refresh')}重试</button></div>`
    : '';
  return `<section class="conf-group bot-prefix-group">
    <h3>${icon('bot')}机器人名字前缀</h3>
    ${warn}
    <div class="line-action">
      ${icon('bot')}
      <span>当前前缀：<strong id="bot-prefix-current">${esc(current || '—')}</strong>${current ? `<span class="muted"> …机器人名字会显示成「${esc(current)} 张三」</span>` : ''}</span>
    </div>
    <div class="button-row">
      <input class="input" id="bot-prefix-input" type="text" maxlength="12" value="${esc(current)}" ${ready ? '' : 'disabled'} placeholder="例如：老王" aria-label="机器人名字前缀">
      <button class="button primary small" data-action="bot-prefix-save" ${ready ? '' : 'disabled'}>${icon('check')}修改</button>
    </div>
    <p class="muted small">2~12 个字符，汉字算 1 个（当前 <span id="bot-prefix-width">0</span>/12）。前缀与名字之间会自动加一个空格，显示成「前缀 张三」。改完<b>要重启服务器</b>才生效：启动时会用新前缀把已有机器人的名字统一换一遍。</p>
  </section>`;
}

function settingsView() {
  const conf = App.state.conf;
  if (!conf) return skeleton(6);
  if (conf.error) return emptyState('warning', t('conf.error', 'The settings cannot be read'), conf.error);
  const count = Object.keys(App.state.pending).length;
  // The Lite version keeps the bot groups and the realm rates: the settings people actually change.
  const groups = conf.groups.filter(group => group.id === 'presets' || conf.settings.some(setting => setting.group === group.id));
  const info = App.state.server || {};
  const realmKey = conf.realm?.key || '';
  const realmOn = realmKey && realmList().some(realm => realm.key === realmKey && realm.state === 'running');
  // While its bots are being recreated (a few minutes), the button says so.
  const purging = realmKey && App.state.realmBusy === realmKey;
  const purge = realmKey ? `<button class="button ghost small" data-action="realm-purge" data-key="${realmKey}" ${realmOn || purging ? 'disabled' : ''}>${icon(purging ? 'refresh' : 'bot')}${esc(purging ? t('realms.purging', 'Recreating its bots…') : t('realms.purge', 'Recreate its bots'))}</button>` : info.bots?.installed && info.canPurgeBots ? `<button class="button ghost small" data-action="purge-bots" ${worldRunning(info) ? `disabled title="${esc(t('server.purgeStop', 'Stop the server first.'))}"` : `title="${esc(t('conf.purgeHint', 'Recreate the random bots (after changing their number, classes or levels): your characters stay. The server must be stopped.'))}"`}>${icon('bot')}${esc(t('server.purge', 'Recreate the bots'))}</button>` : '';
  const logs = `<button class="button ghost small" data-action="open-logs" title="${esc(t('conf.logsHint', 'The server logs (Server.log, errors, bots): the console scrolls too fast, these files keep everything.'))}">${icon('book')}${esc(t('conf.openLogs', 'Open the logs'))}</button>`;
  //By leewheel 2026年11月6日 BUG 反馈入口已移到顶部“检查”左边（瓢虫图标），设置页不再重复放按钮
  const bar = `<div class="conf-bar${count ? ' dirty' : ''}" id="conf-bar"><span>${esc(count ? t('conf.pending', '{n} unsaved change(s)', { n: count }) : t('conf.savedShort', 'All saved.'))}</span><span class="spacer"></span>${count ? `<button class="button ghost small" data-action="conf-discard">${esc(t('conf.discard', 'Discard'))}</button><button class="button primary small" data-action="conf-save">${esc(t('common.save', 'Save'))}</button>${(realmKey ? realmOn : worldRunning(App.state.server)) ? `<button class="button primary small" data-action="conf-save-restart">${esc(t('conf.saveRestart', 'Save and restart'))}</button>` : ''}` : realmKey ? `<button class="button ghost small" data-action="realm-logs" data-key="${realmKey}">${icon('book')}${esc(t('conf.openLogs', 'Open the logs'))}</button>${purge}` : `${logs}${purge}<button class="button ghost small" data-action="conf-history" title="${esc(t('conf.saved', 'Saved. A copy of each file is kept before any change.'))}">${icon('refresh')}${esc(t('conf.history', 'History'))}</button>`}</div>`;
  const tabs = groups.map(group => ({ id: group.id, icon: group.icon, label: loc(group.label) }));
  //By leewheel 2026年11月9日 「全部参数」页签：worldserver.conf 有上千个键，精选页签只露几十个，
  // 玩家改不到的键等于没有参数表。这里把每个 .conf 的所有键（文档/默认值来自 .dist）整页列出、全部可改，
  // 只有数据库账号与启动器必须管理的键（端口/路径/更新开关）保持只读。
  tabs.push({ id: 'allkeys', icon: 'terminal', label: t('conf.tabAllKeys', '全部参数') });
  if (!tabs.some(tab => tab.id === App.state.confGroup)) App.state.confGroup = tabs[0]?.id;
  const changedIn = id => conf.settings.filter(setting => setting.group === id && App.state.pending[pendingKey(setting.file, setting.key)] !== undefined).length;
  const tabButton = tab => `<button class="conf-tab${App.state.confGroup === tab.id && !confSearching() ? ' active' : ''}" data-action="conf-group" data-id="${esc(tab.id)}">${icon(tab.icon)}<span>${esc(tab.label)}</span>${changedIn(tab.id) ? `<em>${changedIn(tab.id)}</em>` : ''}${tab.id === 'presets' && isNew('wizard') ? newDot() : ''}</button>`;
  // The tabs in sections (Start, Bots, World, Tools); a tab of no section goes at the end of the list.
  const placed = new Set((conf.sections || []).flatMap(section => section.groups));
  const sections = [...(conf.sections || []).map(section => ({ label: loc(section.label), tabs: section.groups.map(id => tabs.find(tab => tab.id === id)).filter(Boolean) })), { label: '', tabs: tabs.filter(tab => !placed.has(tab.id)) }].filter(section => section.tabs.length);
  const nav = `<nav class="conf-nav" id="conf-nav">${sections.map(section => `${section.label ? `<div class="conf-section">${esc(section.label)}</div>` : ''}${section.tabs.map(tabButton).join('')}`).join('')}</nav>`;
  // A card announced for later (soon) shows greyed out, next to the recipe it belongs to, and writes nothing.
  const quick = conf.recipes.filter(recipe => ['coa-recommended', 'fresh-level-1', 'self-found-world', 'bots-around-my-level', 'rexxar-like'].includes(recipe.id))
    .filter(recipe => !recipe.soon || conf.recipes.some(item => item.id === 'self-found-world'));
  const recipes = quick.length ? `<div class="recipes">${quick.map(recipe => `<div class="recipe-cell"><button class="recipe${recipe.soon ? ' soon' : ''}" ${recipe.soon ? 'disabled aria-disabled="true"' : `data-action="conf-recipe" data-id="${esc(recipe.id)}"`}><strong>${esc(loc(recipe.title))}${recipe.soon ? `<span class="soon-tag">${esc(t('conf.soon', 'Coming soon'))}</span>` : ''}</strong><small>${esc(loc(recipe.summary))}</small></button></div>`).join('')}</div>` : '';
  const body = App.state.confGroup === 'allkeys' ? allKeysView()
    : `${botPrefixView(App.state.botPrefix)}` + groups.filter(group => group.id === App.state.confGroup).map(group => `<section class="conf-group"><h3>${icon(group.icon)}${esc(loc(group.label))}</h3>${group.id === 'presets' ? presetsView(recipes) : group.id === 'population' ? ramAdvice(conf) : ''}${group.id === 'levels' && selfFoundOn() ? `<p class="status-line self-found-note">${icon('info')}${esc(t('conf.selfFoundLevels', 'Solo self-found is on: the bots only level up by playing (up to 59 without generated gear, geared as usual at 60). The level settings below do not apply, except the bots online around your level.'))}</p>` : ''}${conf.settings.filter(setting => setting.group === group.id).map(settingRow).join('')}</section>`).join('');
  const key = realmKey || 'coa';
  const others = createdRealms().length > 1;
  const banner = !others ? '' : realmBanner(key, realmKey
    //By leewheel 20261208 bug_192 玩家要求配置文件里也别提 CoA：这里说的是"国度沿用了哪个值"，
    // 玩家自己把 CoA 叫"基础"，改成「沿用基础」既保留意思，又不让 CoA 出现在国度的设置页上。
    ? t('realms.confRealm', 'Values marked "along the base" are the base ones. Change one and it becomes this realm\'s own; the lock marks the rules of its game mode.')
    : t('realms.confCoa', 'These values are also those of the other realms, except the ones a realm changes for itself.'));
  //End By leewheel
  App.state.confBody = body;
  //By leewheel 2026-11-03 国度设置页顶部：这个国度单独改过哪些（与主服不同的值），避免只看到一个数字不知道改了什么
  const changes = App.state.realmChanges;
  const changesPanel = !realmKey ? '' : `<details class="realm-changes"${changes?.count ? ' open' : ''}>
    <summary>${icon('info')}<span>${esc(t('conf.realmOwnTitle', '这个国度单独改过的设置：{n} 项', { n: changes?.count ?? 0 }))}</span></summary>
    ${!changes ? `<p class="muted small">${esc(t('conf.realmOwnLoading', '正在读取…'))}</p>`
      : changes.count === 0 ? `<p class="muted small">${esc(t('conf.realmOwnNone', '没有单独改动：这个国度完全沿用基础档的设置。'))}</p>`
      : `<p class="muted small">${esc(t('conf.realmOwnHint', '这些是这个国度与基础档不同的值（粗体是它当前用的，括号里是基础档的值）。没有必填项：想改哪项就改哪项，其余沿用基础档。'))}</p>
        <ul class="realm-change-list">${changes.items.map(item => `<li><code>${esc(item.key)}</code><span class="muted small">${esc(item.file)}</span><br><strong>${esc(item.value)}</strong>${item.base && item.base !== item.value ? ` <span class="muted small">（基础档：${esc(item.base)}）</span>` : ''}</li>`).join('')}</ul>`}
  </details>`;
  const search = `<div class="conf-search">${icon('search')}<input id="conf-search" type="search" spellcheck="false" autocomplete="off" value="${esc(App.state.confSearch || '')}" placeholder="${esc(t('conf.searchHint', 'Search a setting: a word, a name, or a key of the .conf files'))}"></div>`;
  return `${banner}${changesPanel}${bar}${search}<div class="conf-layout">${nav}<div class="conf-pane" id="conf-pane">${confSearching() ? searchView() : body}</div></div>`;
}

// The first tab: the setup wizard, the recipes, and the profiles (the player's own values, out to a file and back).
function presetsView(recipes) {
  return `<div class="preset-cards">
    <div class="preset-card wizard"><div><strong>${icon('star')}${esc(t('wizard.cardTitle', 'Setup wizard'))}</strong><p>${esc(t('wizard.cardText', 'A few simple questions (type of server, level, bots, PvP...) with a recommendation for each, then a summary before anything changes.'))}</p></div><button class="button primary" data-action="setup-wizard">${icon('play')}${esc(t('wizard.open', 'Open the wizard'))}${isNew('wizard') ? newDot() : ''}</button></div>
    <div class="preset-card"><div><strong>${icon('download')}${esc(t('profile.title', 'Your settings profile'))}</strong><p>${esc(t('profile.text', 'Every value you changed, in one file: keep it, share it, or put it on another server. Importing shows the differences first.'))}</p></div><div class="button-row"><button class="button ghost" data-action="profile-export">${icon('download')}${esc(t('profile.export', 'Export'))}</button><button class="button ghost" data-action="profile-import">${icon('folder')}${esc(t('profile.import', 'Import'))}</button></div></div>
  </div><h4 class="preset-head">${esc(t('conf.recipesTitle', 'Ready-made settings'))}</h4>${recipes}`;
}

function settingRow(setting) {
  const conf = App.state.conf;
  const warn = warnings(setting.key);
  const changed = App.state.pending[pendingKey(setting.file, setting.key)] !== undefined;
  //By leewheel 20261201 前置条件不成立的项灰掉（hideOff 的直接不显示），并挂 data-off-* 供改值时即时重算
  const off = settingOff(setting);
  return `<div class="conf-row${changed ? ' changed' : ''}${setting.group === 'levels' && !setting.selfFoundOk && selfFoundOn() ? ' self-found-off' : ''}${off ? ' conf-off' : ''}${setting.hideOff && off ? ' conf-hide' : ''}${setting.origin ? ` from-${setting.origin}` : ''}"${setting.offWhen ? ` data-off-file="${esc(setting.file)}" data-off-key="${esc(setting.key)}"` : ''}><div class="conf-label"><strong>${esc(loc(setting.label))}</strong>${originTag(setting)}<p>${esc(loc(setting.help))}</p><small class="when">${icon('refresh')}${esc(loc(conf.when?.[setting.when]))}</small><div class="conf-warn" data-warn="${esc(setting.key)}" ${warn.length ? '' : 'hidden'}>${icon('info')}<span>${esc(warn.join(' '))}</span></div></div><div class="conf-control">${control(setting)}</div></div>`;
}

// ---------------------------------------------------------------- search in the settings
const confSearching = () => String(App.state.confSearch || '').trim().length >= 2;
// Lower case, without accents, so « experience » finds « expérience ».
const fold = text => String(text || '').toLowerCase().normalize('NFD').replace(/[\u0300-\u036f]/g, '');
function matches(words, ...texts) {
  const haystack = fold(texts.join(' '));
  return words.every(word => haystack.includes(word));
}

// The explained settings first (their name, help and key in every language), then the other keys of the files.
function searchView() {
  const conf = App.state.conf;
  const words = fold(App.state.confSearch).split(/\s+/).filter(Boolean);
  const label = setting => [setting.key, ...Object.values(setting.label || {}), ...Object.values(setting.help || {})];
  const explained = conf.settings.filter(setting => matches(words, ...label(setting)));
  const groupOf = id => conf.groups.find(group => group.id === id);
  const head = (text, count) => `<h3 class="search-head">${esc(text)}<em>${count}</em></h3>`;
  let html = head(t('conf.searchExplained', 'Settings of the launcher'), explained.length);
  html += explained.length ? explained.map(setting => `<div class="search-where">${icon(groupOf(setting.group)?.icon || 'settings')}${esc(loc(groupOf(setting.group)?.label))}</div>${settingRow(setting)}`).join('')
    : `<p class="muted">${esc(t('conf.searchNoneExplained', 'No explained setting matches: look at the keys of the files below.'))}</p>`;
  // A realm's page only changes its own values of the explained settings.
  if (confRealm()) return html;
  const index = App.state.confIndex;
  if (!index) { loadConfIndex(); return `${html}${head(t('conf.searchFiles', 'Every other key of the .conf files'), '…')}${skeleton(2)}`; }
  const curated = new Set(conf.settings.map(setting => `${setting.file}|${setting.key}`));
  const raw = index.filter(entry => !curated.has(`${entry.file}|${entry.key}`) && matches(words, entry.key, entry.description, entry.section, entry.file));
  html += head(t('conf.searchFiles', 'Every other key of the .conf files'), raw.length);
  html += raw.length ? raw.slice(0, 60).map(rawRow).join('') + (raw.length > 60 ? `<p class="muted">${esc(t('conf.searchMore', '{n} more: add a word to narrow the search.', { n: raw.length - 60 }))}</p>` : '')
    : `<p class="muted">${esc(t('conf.searchNone', 'Nothing found.'))}</p>`;
  return html;
}

// A key of a .conf file without an explanation of ours: its description from the .dist, its default, and the value.
function rawRow(entry) {
  const changed = App.state.pending[pendingKey(entry.file, entry.key)] !== undefined;
  const locked = entry.locked ? `<small class="when">${icon('key')}${esc(entry.locked === 'secret' ? t('conf.lockedSecret', 'Database credentials: managed by the repack.') : (entry.locked || t('conf.lockedRepack', 'Rewritten by the repack at every start.')))}</small>` : '';
  const def = entry.default !== null && entry.default !== undefined && String(entry.default) !== String(entry.value) ? `<small class="when">${esc(t('conf.searchDefault', 'Default: {value}', { value: entry.default }))}</small>` : '';
  const setting = { ...entry, value: entry.value };
  const input = entry.locked ? `<code>${esc(entry.locked === 'secret' ? '••••' : entry.value)}</code>` : control(setting);
  return `<div class="conf-row raw${changed ? ' changed' : ''}"><div class="conf-label"><strong class="raw-key">${esc(entry.key)}</strong><span class="origin coa">${esc(entry.file)}</span>${entry.description ? `<p>${esc(entry.description)}</p>` : ''}${def}${locked}</div><div class="conf-control">${input}</div></div>`;
}

let confIndexLoading = null;
function loadConfIndex() {
  if (confIndexLoading) return;
  confIndexLoading = App.api.serverSettingsIndex().then(list => { App.state.confIndex = list; }).catch(() => { App.state.confIndex = []; })
    .finally(() => { confIndexLoading = null; const pane = $('#conf-pane'); if (pane && (confSearching() || App.state.confGroup === 'allkeys')) pane.innerHTML = confSearching() ? searchView() : allKeysView(); });
}

//By leewheel 2026年11月9日 「全部参数」视图：按文件列出 .conf 的每一个键（说明/默认值来自 .conf.dist），
// 分小节折叠展示。数据库账号与启动器管理的键照常只读；编辑走与其它页签完全相同的 pending/save 通路。
function allKeysView() {
  const conf = App.state.conf;
  const files = conf.files || [];
  if (!files.length) return `<p class="muted">${esc(t('conf.allNone', '没有可编辑的 .conf 文件。'))}</p>`;
  if (!files.some(file => file.id === App.state.confFile)) App.state.confFile = files[0].id;
  const picker = `<div class="conf-file-picker"><label>${esc(t('conf.allFile', '文件'))}</label><select id="conf-file">${files.map(file => `<option value="${esc(file.id)}"${file.id === App.state.confFile ? ' selected' : ''}>${esc(file.name)}</option>`).join('')}</select></div>`
    + `<div class="conf-file-picker"><label>${esc(t('conf.allFilter', '过滤'))}</label><input id="allkeys-filter" type="search" spellcheck="false" autocomplete="off" value="${esc(App.state.allKeysFilter || '')}" placeholder="${esc(t('conf.allFilterHint', '输入键名或说明里的词'))}"></div>`;
  if (!App.state.confIndex) { loadConfIndex(); return `${picker}<p class="muted">${esc(t('conf.allLoading', '正在读取全部参数…'))}</p>`; }
  return `${picker}<p class="muted small">${esc(t('conf.allHint', '这一页列出该文件里的每一个键：说明与默认值来自 .conf.dist，保存方式与其它页签完全一样。带锁的项由整合包管理，数据库账号不在这里显示。'))}</p><div id="allkeys-results">${allKeysResults()}</div>`;
}

// 只重绘结果区（筛选框在结果区外面，重绘不丢焦点）
function allKeysResults() {
  const index = App.state.confIndex || [];
  const rows = index.filter(entry => entry.file === App.state.confFile);
  const words = fold(App.state.allKeysFilter || '').split(/\s+/).filter(Boolean);
  const list = words.length ? rows.filter(entry => matches(words, entry.key, entry.description, entry.section)) : rows;
  if (!list.length) return `<p class="muted">${esc(t('conf.searchNone', 'Nothing found.'))}</p>`;
  const sections = new Map();
  for (const entry of list) {
    const name = entry.section || t('conf.allUngrouped', '其它');
    if (!sections.has(name)) sections.set(name, []);
    sections.get(name).push(entry);
  }
  return [...sections.entries()].map(([name, items]) => `<details class="allkeys-section"${words.length || sections.size <= 4 ? ' open' : ''}><summary>${esc(name)}<em>${items.length}</em></summary>${items.map(rawRow).join('')}</details>`).join('');
}

// Where a value of a realm comes from: Conquest of Azeroth, the realm itself (back to CoA in one click), or its mode.
function originTag(setting) {
  if (!setting.origin) return '';
  if (setting.origin === 'mode') return `<span class="origin mode">${icon('key')}${esc(t('realms.fromMode', 'Set by the game mode'))}</span>`;
  if (setting.origin === 'own') return `<span class="origin own">${esc(t('realms.fromRealm', 'This realm only'))}<button class="link-button" data-action="conf-reset" data-file="${esc(setting.file)}" data-key="${esc(setting.key)}">${icon('refresh')}${esc(t('realms.backToCoa', 'Back to the base value ({value})', { value: setting.coaValue }))}</button></span>`;
  return `<span class="origin coa">${esc(t('realms.fromCoa', 'Along the base'))}</span>`;
}

function patchConfBar() {
  const holder = document.createElement('div');
  holder.innerHTML = settingsView();
  $('#conf-bar')?.replaceWith(holder.querySelector('#conf-bar'));
  $('#conf-nav')?.replaceWith(holder.querySelector('#conf-nav'));
  for (const element of $$('[data-warn]')) {
    const list = warnings(element.dataset.warn);
    element.hidden = !list.length;
    element.querySelector('span').textContent = list.join(' ');
  }
}

document.addEventListener('input', event => {
  const target = event.target;
  if (target.id === 'conf-search') {
    App.state.confSearch = target.value;
    const pane = $('#conf-pane');
    if (pane) pane.innerHTML = confSearching() ? searchView() : App.state.confBody || '';
    $$('.conf-tab').forEach(tab => tab.classList.toggle('active', !confSearching() && tab.dataset.id === App.state.confGroup));
    return;
  }
  if (target.id === 'conf-file') {
    App.state.confFile = target.value;
    const results = $('#allkeys-results');
    if (results) results.innerHTML = allKeysResults();
    return;
  }
  if (target.id === 'allkeys-filter') {
    // 过滤只重绘结果区（200ms 防抖），输入框自身不重建、不丢焦点
    App.state.allKeysFilter = target.value;
    clearTimeout(App.state.allKeysDebounce);
    App.state.allKeysDebounce = setTimeout(() => { const results = $('#allkeys-results'); if (results) results.innerHTML = allKeysResults(); }, 200);
    return;
  }
  if (target.id === 'upgrade-folder') App.state.upgradeFolder = target.value;
  if (target.id === 'with-bots') App.state.withBots = target.checked;
  if (!target.dataset?.confKey) return;
  const { confFile: file, confKey: key, confKind: kind } = target.dataset;
  const value = target.type === 'checkbox' ? (target.checked ? '1' : '0') : target.value;
  //By leewheel 20261201 滑杆拖动时同步右边那个数字（output），不然只有松手才刷新
  if (target.type === 'range') { const out = target.parentElement?.querySelector('output'); if (out) out.textContent = out.textContent.replace(/^-?\d+/, value); }
  const setting = App.state.conf.settings.find(item => item.file === file && item.key === key) || App.state.confIndex?.find(item => item.file === file && item.key === key) || { value: '' };
  const id = pendingKey(file, key);
  if (String(value).trim() === String(setting.value).trim()) delete App.state.pending[id];
  else App.state.pending[id] = { file, key, value, kind };
  target.closest('.conf-row')?.classList.toggle('changed', App.state.pending[id] !== undefined);
  //By leewheel 20261201 改的是别人挂在 offWhen 上的主开关时，立刻把从属行的灰化状态重算一遍
  for (const row of $$('[data-off-key]')) {
    const other = App.state.conf.settings.find(item => item.file === row.dataset.offFile && item.key === row.dataset.offKey);
    if (!other) continue;
    const isOff = settingOff(other);
    row.classList.toggle('conf-off', isOff);
    row.classList.toggle('conf-hide', !!(other.hideOff && isOff));
  }
  patchConfBar();
});

//By leewheel 2026年11月6日 BUG 反馈对话框（对齐参考启动器 PlusLauncherGeneralVersion：
// QQ/标题/详细描述必填，截图可选多张，日志可勾选；提交时产品名固定 COA，否则上传点不认）。
function showBugReport() {
  App.state.bugShots = App.state.bugShots || [];
  App.state.bugUnsubscribe = App.state.bugUnsubscribe || null;
  const shots = () => App.state.bugShots;
  const shotLine = () => `<div class="button-row"><button class="button ghost small" type="button" data-action="bug-add-shot">添加截图</button><button class="button ghost small" type="button" data-action="bug-clear-shots">清空</button><span class="muted small" id="bug-shot-count">已选 ${shots().length} 张</span></div>`;
  const body = `<div class="bug-form">
    <p class="conf-warn">${icon('warning')}<span>请写清 BUG 涉及的具体名称（有 ID 最好）：物品 / 任务 / NPC / 技能 / 地图 / 副本。没有名称与 ID，管理员无法在几万条数据里定位。</span></p>
    <label class="field"><span>QQ 号（必填，方便管理员联系你）</span><input id="bug-qq" maxlength="20" autocomplete="off"></label>
    <label class="field"><span>BUG 标题（必填，一句话说明问题）</span><input id="bug-title" maxlength="60" autocomplete="off"></label>
    <label class="field"><span>BUG 详细描述（必填：怎么触发的、期望结果、实际结果）</span><textarea id="bug-desc" rows="7"></textarea></label>
    <div class="field"><span>BUG 截图（可选，可多张）</span>${shotLine()}</div>
    <label class="check"><input type="checkbox" id="bug-logs" checked><span>附带日志尾部（Server.log / Errors.log / 机器人日志 各取最后 2MB）</span></label>
    <div id="bug-progress"></div>
  </div>`;
  const footer = `<footer class="dialog-foot"><button class="button ghost" data-action="dialog-close">取消</button><button class="button primary" data-action="bug-submit">提交</button></footer>`;
  dialog.open(`${dialog.header('问题反馈', '提交到 BUG 服务（产品：COA）')}<div class="dialog-content">${body}</div>${footer}`, 'wide');
}

function bugProgress(payload) {
  const box = document.getElementById('bug-progress');
  if (!box) return;
  const pct = Math.max(0, Math.min(100, Math.round(payload.pct || 0)));
  box.innerHTML = `<div class="release-run"><div class="release-bar"><span data-pct="${pct}"></span></div><div class="release-pct">${pct}%</div><p class="release-status">${esc(payload.message || '')}</p></div>`;
  applyBars(box);
}

// ---------------------------------------------------------------- page
App.pages.server = {
  render() {
    const s = App.state;
    const info = s.server;
    if (!info) return `<div class="page server">${skeleton(6)}</div>`;
    if (info.error) return `<div class="page server">${emptyState('warning', t('server.error', 'The server panel is unavailable'), info.error)}</div>`;
    if (!info.path && s.srvTab !== 'install') s.srvTab = 'install';
    const tabs = `<nav class="subtabs">${SRV_TABS.filter(([id]) => id !== 'settings' || info.path).map(([id, iconName, key, fallback]) => `<button class="subtab${s.srvTab === id ? ' active' : ''}" data-action="srv-tab" data-id="${id}" ${!info.path && id !== 'install' ? 'disabled' : ''}>${icon(iconName)}<span>${esc(t(key, fallback))}</span>${id === 'settings' && Object.keys(s.pending).length ? `<em>${Object.keys(s.pending).length}</em>` : ''}${id === 'settings' && (isNew('settings') || isNew('wizard')) ? newDot() : ''}${(id === 'upgrade' && s.updates.core) || (id === 'install' && s.updates.bots) ? '<i class="dot"></i>' : ''}</button>`).join('')}</nav>`;
    const view = { services: servicesView, install: installView, backups: backupsView, upgrade: upgradeView, modules: modulesView, settings: settingsView }[s.srvTab];
    return `<div class="page server"><div class="page-head"><div><span class="eyebrow">${esc(t('server.eyebrow', 'On this PC'))}</span><h1>${esc(App.state.srvTab === 'settings' ? t('server.settingsTitle', 'Server settings') : t('server.title', 'Local server'))}</h1></div></div>${updateBanner()}<div class="srv-tabs-row">${tabs}${s.srvTab === 'settings' && info.path && App.state.conf && !App.state.conf.error ? realmPicker(App.state.conf.realm?.key || 'coa', 'conf-realm') : ''}</div><div class="srv-body">${view(info)}</div></div>`;
  },
  mount() {
    if (!App.state.server) loadServer();
    //By leewheel 2026年11月8日 前缀输入框实时显示已用宽度（汉字 2、英文 1），超出 12 直接标出来
    const input = document.getElementById('bot-prefix-input');
    if (input && !input.dataset.bound) {
      input.dataset.bound = '1';
      //By leewheel 2026年11月8日 按「字符数」校验（汉字算 1 个）：角色名第一段最多 12 个字符，
      // 默认前缀「艾泽拉斯守护者」就是 7 个，老的「汉字算 2」口径连默认值都过不了。
      const update = () => {
        const chars = [...String(input.value || '').trim()];
        const count = chars.length;
        const label = document.getElementById('bot-prefix-width');
        if (label) label.textContent = count > 12 ? `${count}（超出，最多 12）` : String(count);
        const save = document.querySelector('[data-action="bot-prefix-save"]');
        if (save) save.disabled = count > 12 || count < 2;
      };
      input.addEventListener('input', update);
      update();
    }
  },
};

// Says what is new and leads to the sub-tab that installs it.
function updateBanner() {
  const { core, bots } = App.state.updates;
  const rows = [];
  if (core) rows.push(`<div class="update-banner"><i class="dot"></i><span>${esc(t('updates.core', 'New server version available: {version}', { version: core }))}</span><button class="button primary small" data-action="srv-tab" data-id="upgrade">${esc(t('updates.see', 'See'))}</button></div>`);
  if (bots) rows.push(`<div class="update-banner"><i class="dot"></i><span>${esc(t('updates.bots', 'New bots version available: {version}', { version: bots }))}</span><button class="button primary small" data-action="srv-tab" data-id="install">${esc(t('updates.see', 'See'))}</button></div>`);
  return rows.join('');
}

// Live updates redraw only what changed, never a form being typed in.
function patchServer() {
  if (App.state.tab !== 'server' || $('#dialog').open) return;
  if (['services', 'install'].includes(App.state.srvTab) && !$('#ga-name:focus, #ga-password:focus')) App.refresh('server');
}

async function checkServer(force = false, quiet = false) {
  const result = await App.api.checkServer(force);
  if (result.disabled) return result;
  App.state.serverCheck = result;
  refreshUpdates();
  if (!quiet && !result.needsUpdate) toast(t('server.upToDate', 'Up to date'), 'success');
  App.refresh('server');
  return result;
}

async function updateServer(force = false) {
  const info = App.state.server;
  const check = await checkServer(force, true);
  if (!check.needsUpdate && info.installed) { toast(t('server.upToDate', 'Up to date'), 'success'); return; }
  const ok = await confirmDialog({
    title: info.installed ? t('server.updateTitle', 'Update the server to {version}?', { version: check.version }) : t('server.installTitle', 'Install the server {version}?', { version: check.version }),
    body: esc(t('server.updateBody', '{files} files ({size}) are downloaded, verified and installed. Your database and settings are kept.', { files: formatNumber(check.files), size: formatBytes(check.bytes) })),
    confirm: t('play.apply', 'Download and install'),
  });
  if (!ok) return;
  // A first install brings the bots too unless the player unticked them.
  const withBots = !info.installed && info.bots && App.state.withBots !== false;
  App.state.server = await App.api.updateServer(force);
  App.state.serverCheck = { ...check, needsUpdate: false };
  refreshUpdates();
  toast(t('server.updated', 'Server files are ready.'), 'success');
  App.refresh('server');
  App.state.verify = null;
  if (withBots && App.state.server.installed && !App.state.server.bots?.installed) {
    try { await installBotsNow(); }
    catch (error) { App.state.botsError = translateError(error.message); App.refresh('server'); throw error; }
  }
}

async function installBotsNow() {
  App.state.upgradeLog = [];
  App.state.botsError = '';
  App.state.server.bots.installing = true;
  App.refresh('server');
  try { App.state.server = await App.api.installBots(); }
  finally { if (App.state.server.bots) App.state.server.bots.installing = false; }
  App.state.botsCheck = null;
  refreshUpdates();
  if (App.state.server.addonInstalled) { toast(t('bots.addonInstalled', '{name} is installed in your game.', { name: App.state.server.addonInstalled }), 'success'); loadAddons(); }
  toast(t('bots.done', 'The bots are ready. Start the server to meet them.'), 'success');
  App.refresh('server');
  if (App.state.verify && typeof runVerify === 'function') runVerify(false);
}

document.addEventListener('submit', event => {
  const form = event.target;
  if (form.id !== 'game-account' && form.id !== 'home-account') return;
  event.preventDefault();
  const button = form.querySelector('[type=submit]');
  const [nameInput, passwordInput] = form.querySelectorAll('input');
  guard(async () => {
    const name = nameInput.value.trim();
    const output = await App.api.createGameAccount(name, passwordInput.value, !!form.querySelector('#ga-gm, .ga-gm')?.checked);
    passwordInput.value = '';
    if (form.id === 'home-account') nameInput.value = '';
    toast(output || t('server.accountCreated', 'Account {name} created.', { name: name.toUpperCase() }), 'success');
  }, button);
});

Object.assign(App.actions, {
  //By leewheel 2026年11月8日 机器人名字前缀：保存到数据库 / 数据库起好后重试读取
  'bot-prefix-save': () => guard(async () => {
    const input = document.getElementById('bot-prefix-input');
    const value = String(input?.value || '').trim();
    if (!value) { toast('前缀不能为空'); return; }
    // 前端同一套校验（字符数：汉字算 1 个），避免白跑一趟数据库
    const count = [...value].length;
    if (count < 2) { toast('前缀太短：至少要 2 个字符'); return; }
    if (count > 12) { toast(`前缀太长：最多 12 个字符（汉字也算 1 个，当前 ${count}）`); return; }
    const result = await App.api.botsPrefixSet(value);
    App.state.botPrefix = { ok: true, prefix: result.prefix, maxChars: 12, minChars: 2 };
    App.refresh('server');
    toast(`前缀已改为「${result.prefix}」—— 重启服务器后生效`);
  }),
  'bot-prefix-reload': () => guard(async () => {
    App.state.botPrefix = null;
    await loadBotPrefix();
    App.refresh('server');
  }),
  //By leewheel 2026年11月5日 游戏内时间：读/存 configs\modules\coa.conf 的 CoA.Clock.*
  'clock-mode': button => { const input = document.getElementById('clock-time'); if (input) input.disabled = button.value !== '1'; },
  //By leewheel 2026年11月6日 BUG 反馈：打开表单、加/清截图、提交（product 由主进程固定为 COA）
  'bug-report': () => showBugReport(),
  'bug-add-shot': () => guard(async () => {
    const files = await App.api.pickBugScreenshots();
    if (!files?.length) return;
    App.state.bugShots = [...(App.state.bugShots || []), ...files].slice(0, 20);
    const label = document.getElementById('bug-shot-count');
    if (label) label.textContent = `已选 ${App.state.bugShots.length} 张`;
  }),
  'bug-clear-shots': () => { App.state.bugShots = []; const label = document.getElementById('bug-shot-count'); if (label) label.textContent = '已选 0 张'; },
  'bug-submit': button => guard(async () => {
    const qq = document.getElementById('bug-qq')?.value.trim() || '';
    const title = document.getElementById('bug-title')?.value.trim() || '';
    const description = document.getElementById('bug-desc')?.value.trim() || '';
    const includeLogs = document.getElementById('bug-logs')?.checked !== false;
    if (!qq) { toast('请填写 QQ 号'); return; }
    if (!title) { toast('请填写 BUG 标题'); return; }
    if (!description) { toast('请填写详细描述'); return; }
    if (button) button.disabled = true;
    if (App.state.bugUnsubscribe) { App.state.bugUnsubscribe(); App.state.bugUnsubscribe = null; }
    App.state.bugUnsubscribe = App.api.onBugReportProgress(payload => bugProgress(payload));
    bugProgress({ pct: 1, message: '准备提交…' });
    try {
      const result = await App.api.submitBugReport({ qq, title, description, includeLogs, screenshots: App.state.bugShots || [] });
      const box = document.getElementById('bug-progress');
      if (result?.ok) {
        const id = Number(result.id) > 0 ? `单号 #${result.id}` : '已收到';
        toast(`问题已提交（${id}）`, 'success');
        if (box) box.innerHTML = `<div class="release-finished"><p><strong>提交成功：${esc(id)}</strong></p><p class="muted small">压缩包：${esc(result.zipName || '')}；管理员会按 QQ 联系你。</p><p class="muted small">请截图或记下这个单号。</p></div>`;
        App.state.bugShots = [];
      } else {
        if (box) box.innerHTML = `<div class="error-wrap"><pre class="error-box" id="bug-error-text">${esc(result?.message || '提交失败')}</pre><div class="error-actions"><button class="button small" data-action="bug-copy-error">复制错误信息</button></div></div>`;
        toast('提交失败，请把错误信息发给管理员', 'warning');
      }
    } catch (error) {
      bugProgress({ pct: 0, message: `提交失败：${String(error?.message || error)}` });
      toast('提交失败', 'warning');
    } finally {
      if (App.state.bugUnsubscribe) { App.state.bugUnsubscribe(); App.state.bugUnsubscribe = null; }
      if (button) button.disabled = false;
    }
  }),
  'bug-copy-error': async () => {
    const text = document.getElementById('bug-error-text')?.textContent || '';
    if (!text) return;
    try { await App.api.copyText(text); toast('已复制', 'success'); } catch { toast('复制失败'); }
  },
  'clock-save': button => guard(async () => {
    const mode = Number(document.querySelector('input[name="clock-mode"]:checked')?.value || 0);
    const raw = document.getElementById('clock-time')?.value || '08:00';
    const [hour, minute] = raw.split(':').map(Number);
    const saved = await App.api.setClock({ mode, hour: Number.isFinite(hour) ? hour : 8, minute: Number.isFinite(minute) ? minute : 0 });
    App.state.clock = saved;
    toast(t('server.clockSaved', '已保存游戏内时间：{mode}', { mode: Number(saved.mode) === 1 ? `${String(saved.hour).padStart(2, '0')}:${String(saved.minute).padStart(2, '0')}` : t('server.clockLocalShort', '跟随电脑本地时间') }), 'success');
    App.refresh('server');
  }, button),
  // An existing account gets the password typed in the form (the console's account set password).
  'account-password': button => guard(async () => {
    const name = $('#ga-name').value.trim();
    const output = await App.api.setAccountPassword(name, $('#ga-password').value);
    $('#ga-password').value = '';
    toast(output || t('server.passwordChanged', 'New password for {name}.', { name: name.toUpperCase() }), 'success');
  }, button),

  'conf-group': button => { App.state.confGroup = button.dataset.id; App.state.confSearch = ''; App.refresh('server'); $('#view')?.scrollTo({ top: 0 }); },
  'srv-tab': button => guard(async () => {
    if (button.dataset.id === 'settings') markSeen('settings');
    const s = App.state;
    if (s.srvTab === 'settings' && button.dataset.id !== 'settings' && Object.keys(s.pending).length && !(await confirmDialog({ title: t('conf.unsaved', 'Unsaved changes'), body: esc(t('conf.unsavedBody', 'Discard the changes that are not saved?')), confirm: t('conf.discard', 'Discard'), danger: true }))) return;
    if (button.dataset.id !== 'settings') s.pending = {};
    s.srvTab = button.dataset.id;
    if (s.tab !== 'server') App.go('server'); else App.refresh('server');
    loadServerTab(true);
  }),
  //By leewheel 2026年11月8日 点了立刻有反馈：拉 mysqld 要 5~10 秒，只把按钮置灰看着像没反应
  'service-start': button => guard(async () => {
    const id = button.dataset.id;
    toast(id === 'mysql' ? '正在启动数据库…' : t('server.startingOne', '正在启动服务…'));
    App.state.server = await App.api.startService(id);
    App.refresh('server');
    //By leewheel 2026年11月8日 首页服务卡的灯和文案来自检查结果，只刷新 server 不会重算，
    // 于是库已经起来了卡片还写着"已停止"、灯也不变。启动完必须重跑一次检查。
    if (typeof runVerify === 'function') runVerify(false).catch(() => {});
    probeRealm();
  }, button),
  'service-stop': button => guard(async () => {
    App.state.server = await App.api.stopService(button.dataset.id);
    App.refresh('server');
    if (typeof runVerify === 'function') runVerify(false).catch(() => {});
  }, button),
  'service-start-all': button => guard(async () => {
    // Starting the server takes a while (with realms: MySQL, their worlds, then the login): the home page says so meanwhile.
    App.state.startingAll = true;
    App.render();
    //By leewheel 2026年11月26日 启动超过 4 分钟还没回来时给一句话：老大实弹（11-26）界面一直停在
    // 「正在启动服…」、又没有日志，只能干等。现在至少告诉他去看 logs\launcher-start.log 的哪一步。
    const slow = setTimeout(() => toast('启动超过 4 分钟还没结束：先看一眼 Server\\logs\\launcher-start.log，最后一行就是现在停在的步骤。', 'warning'), 240000);
    try { App.state.server = await App.api.startService('all'); }
    finally { clearTimeout(slow); App.state.startingAll = false; App.render(); if (typeof loadRealms === 'function') loadRealms(); }
    App.refresh('server');
    if (typeof runVerify === 'function') runVerify(false).catch(() => {});
    toast(t('server.allGood', 'Everything is running'), 'success');
    probeRealm();
  }, button),
  'service-stop-all': button => guard(async () => {
    App.state.stoppingAll = true;
    App.render();
    try { App.state.server = await App.api.stopService('all'); }
    finally { App.state.stoppingAll = false; App.render(); if (typeof loadRealms === 'function') loadRealms(); }
    if (typeof runVerify === 'function') runVerify(false).catch(() => {});
  }, button),
  'service-log': button => guard(async () => {
    const id = button.dataset.id;
    const text = await App.api.serviceLog(id);
    dialog.open(`${dialog.header(t('server.logOf', 'Log: {name}', { name: id }))}<div class="dialog-content"><pre class="log">${esc(text || t('server.noLog', 'Nothing logged yet.'))}</pre></div>`, 'wide');
    //By leewheel 2026年11月4日 老大要求“启动中和已启动都要刷日志”：面板打开后每 1.5 秒重取一次尾巴，
    // 世界服从加载到跑起来的全过程都能实时看到；面板一关就停止刷新，服务停掉时显示空白。
    const element = $('#dialog');
    const pre = $('#dialog .log');
    if (!pre) return;
    let stopped = false;
    element.addEventListener('close', () => { stopped = true; }, { once: true });
    pre.scrollTop = pre.scrollHeight;
    const tick = async () => {
      if (stopped || !element.open) { stopped = true; return; }
      const tail = await App.api.serviceLog(id).catch(() => '');
      if (stopped || !element.open) { stopped = true; return; }
      const next = tail || t('server.noLog', 'Nothing logged yet.');
      // 内容没变就不动 DOM：玩家往上翻看时不会被拉回底部；原本停在底部则继续跟随。
      if (pre.textContent !== next) {
        const atBottom = pre.scrollHeight - pre.scrollTop - pre.clientHeight < 40;
        pre.textContent = next;
        if (atBottom) pre.scrollTop = pre.scrollHeight;
      }
      setTimeout(tick, 1500);
    };
    setTimeout(tick, 1500);
  }, button),
  'modules-squidbots': button => guard(async () => {
    App.state.modules = await App.api.modulesSquidbots(button.dataset.on !== '1');
    App.state.server = await App.api.serverInfo().catch(() => App.state.server);
    App.render();
  }, button),
  'modules-multirace': button => guard(async () => {
    const on = button.dataset.on !== '1';
    let body;
    // The repack's own switch says first what it would do (nothing written): the characters that change race.
    const plan = await App.api.modulesMultiracePlan(on).catch(() => null);
    const moved = plan?.characters || [];
    const back = plan?.restored || [];
    const list = items => `<ul class="notes small">${items.slice(0, 12).map(item => `<li>${esc(item)}</li>`).join('')}${items.length > 12 ? `<li>… +${items.length - 12}</li>` : ''}</ul>`;
    if (on) {
      body = esc(t('modules.onBody', 'The added races are switched on and the random bots recreated with every race at the next start (a few minutes). Every player needs the patched game client, or their game crashes when it meets an added race.'));
      if (back.length) body += ` <strong>${esc(t('modules.onPlayers', '{n} character(s) of players get their race and look back.', { n: back.length }))}</strong>${list(back.map(item => item.name))}`;
    } else if (plan) {
      body = esc(t('modules.offBodyScript', 'The added races are switched off and the random bots recreated without them at the next start.'));
      if (moved.length) body += ` <strong>${esc(t('modules.offMoved', '{n} character(s) of players change race (a base race of their side) and choose their look at their next login. Their race comes back when Multirace is switched on again.', { n: moved.length }))}</strong>${list(moved.map(item => `${item.name}: ${raceName(item.from)} → ${raceName(item.to)}`))}`;
    } else {
      const count = await App.api.modulesCustomCharacters();
      body = esc(t('modules.offBody', 'The added races are switched off and the random bots recreated without them at the next start. Characters of players are never changed.'))
        + (count ? ` <strong>${esc(t('modules.offPlayers', '{n} character(s) of players use an added race: they cannot log in while Multirace is off.', { n: count }))}</strong>` : '');
    }
    if (!await confirmDialog({ title: on ? t('modules.onTitle', 'Switch Multirace on?') : t('modules.offTitle', 'Switch Multirace off?'), body, confirm: on ? t('modules.on', 'Switch on') : t('modules.off', 'Switch off'), danger: !on })) return;
    toast(t('modules.working', 'Switching… the random bots are being recreated.'));
    App.state.modules = await App.api.modulesMultirace({ on, bots: true });
    toast(on ? t('modules.onDone', 'Multirace is on. Start the server: the bots are recreated with every race.') : t('modules.offDone', 'Multirace is off. Start the server: the bots are recreated without the added races.'), 'success');
    App.render();
  }, button),
  'source-link': button => guard(() => App.api.openSource(button.dataset.id)),
  'ach-clean': button => guard(async () => {
    if (!await confirmDialog({ title: t('ach.confirmTitle', 'Clean the achievements of the bots?'), body: esc(t('ach.confirmBody', 'The server must be stopped. The achievement tables of every realm are saved in Backups, then the achievement progress of the random bots is deleted. Your characters keep theirs. A few minutes on a big server.')), confirm: t('ach.button', 'Clean') })) return;
    const release = holdDialog(t('ach.running', 'Cleaning the achievements of the bots'), t('ach.runningBody', 'Saving, then deleting by batches. Keep the launcher open.'));
    let done;
    try { done = await App.api.achievementsClean(); } finally { release(); }
    toast(t('ach.done', '{n} rows of bots deleted. A backup of the tables is in Backups.', { n: done.reduce((sum, item) => sum + item.deleted, 0).toLocaleString() }), 'success');
    App.state.achSize = await App.api.achievementsSize().catch(() => null);
    App.refresh('server');
  }, button),
  'modules-enchanter': button => guard(async () => {
    App.state.modules = await App.api.modulesEnchanter(button.dataset.on !== '1');
    toast(t('modules.restartNeeded', 'Saved: it applies at the next start of the server.'), 'success');
    App.render();
  }, button),
  'modules-dungeon': button => guard(async () => {
    App.state.modules = await App.api.modulesDungeon(button.dataset.on !== '1');
    toast(t('modules.restartNeeded', 'Saved: it applies at the next start of the server.'), 'success');
    App.render();
  }, button),
  'modules-ahbot': button => guard(async () => {
    App.state.modules = await App.api.modulesAhbot(button.dataset.on !== '1');
    toast(t('modules.restartNeeded', 'Saved: it applies at the next start of the server.'), 'success');
    App.render();
  }, button),
  // Only the bot's auctions go; players who had bid on them get their money back (done by the server).
  'ahbot-settings': button => guard(() => ahbotDialog(button.dataset.key || ''), button),
  'mind-settings': button => guard(() => mindDialog(), button),
  'modules-ahbot-empty': button => guard(async () => {
    if (!await confirmDialog({ title: t('modules.ahbotEmptyTitle', 'Empty the auction house?'), body: esc(t('modules.ahbotEmptyBody', 'Every auction of the bot is removed and the players who bid on them get their money back. Auctions of real players are not touched.')), confirm: t('modules.ahbotEmpty', 'Empty the auction house'), danger: true })) return;
    await App.api.modulesAhbotEmpty();
    toast(t('modules.ahbotEmptied', 'The auctions of the bot were removed.'), 'success');
  }, button),
  'modules-manastorm': button => guard(async () => {
    const on = button.dataset.on !== '1';
    // Switching it on always says first that every player needs the client files.
    if (on && !await manastormClientDialog(true)) return;
    App.state.modules = await App.api.modulesManastorm(on);
    toast(t('modules.restartNeeded', 'Saved: it applies at the next start of the server.'), 'success');
    App.render();
  }, button),
  'manastorm-files': () => manastormClientDialog(false),
  'modules-rotation': button => guard(async () => {
    App.state.modules = await App.api.modulesRotation(button.dataset.on !== '1');
    toast(t('modules.restartNeeded', 'Saved: it applies at the next start of the server.'), 'success');
    App.render();
  }, button),
  'modules-client': button => guard(async () => {
    const on = button.dataset.on === '1';
    if (!on && !await confirmDialog({ title: t('modules.clientOffTitle', 'Switch the race patch off in your game?'), body: esc(t('modules.clientOffBody', 'Its files are renamed to .disabled (nothing is deleted). Do it to play on a server without the added races; switch it back on at any time.')) + `<br><small class="muted">${esc((App.state.modules?.multirace?.client?.active || []).join(', '))}</small>`, confirm: t('modules.clientOff', 'Switch it off in my game') })) return;
    App.state.modules = await App.api.modulesClientPatch(on);
    App.render();
  }, button),
  'open-logs': button => guard(() => App.api.openLogs(), button),
  'purge-bots': button => guard(async () => {
    if (!await confirmDialog({ title: t('server.purgeTitle', 'Recreate the random bots?'), body: esc(t('server.purgeBody', 'Every random bot is deleted and created again at the next start. Your own characters are not touched.')), confirm: t('server.purge', 'Recreate the bots'), danger: true })) return;
    const release = holdDialog(t('server.purgingTitle', 'Recreating the bots'), t('server.purgingBody', 'The server starts, deletes the random bots and stops by itself: a few minutes. Keep the launcher open.'));
    try { await App.api.purgeBots(); } finally { release(); }
    toast(t('server.purged', 'Random bots deleted. They come back at the next start.'), 'success');
  }, button),
  'server-choose': button => guard(async () => { const info = await App.api.chooseServer(); if (info) { Object.assign(App.state, { server: info, serverCheck: null, botsCheck: null, conf: null, backups: null, upgrade: null, verify: null, network: null, botsError: '', pending: {} }); App.refresh('server'); if (info.installed) checkServer(false, true).catch(() => {}); App.reloadAll(); } }, button),
  'server-folder': () => guard(() => App.api.openServerFolder()),
  'server-update': button => guard(() => updateServer(false), button),
  'server-check': button => guard(() => checkServer(false), button),
  'server-repair': button => guard(async () => { const result = await checkServer(true, true); if (result.needsUpdate) await updateServer(true); else toast(t('play.nothingToRepair', 'Every file checked: nothing to repair.'), 'success'); }, button),
  'server-pause': () => App.api.pauseServer(),
  //By leewheel 2026年11月5日 “机器人”标题旁的帮助：打开内嵌的机器人指南（离线可看）
  'bots-help': () => showBotHelp(),
  'bots-check': button => guard(async () => { App.state.botsCheck = await App.api.checkBots(false); refreshUpdates(); if (!App.state.botsCheck.needsUpdate) toast(t('server.upToDate', 'Up to date'), 'success'); App.refresh('server'); }, button),
  'bots-install': button => guard(async () => {
    //By leewheel 20261201 发布版机器人内置核心、没有独立安装器（serverInfo 的 bots=null）。
    //  若这里仍被调用（例如旧的检查缓存里留有 bots-install 按钮），别读 null.installed 崩溃，给玩家一句明白话。
    if (!App.state.server?.bots) {
      toast(t('bots.builtInNoInstaller', '这一版机器人已内置在核心里，没有单独的“重装机器人”按钮。机器人数据库需要通过更新包恢复；你的角色不受影响。'), 'warning');
      return;
    }
    const b = App.state.server.bots;
    // The bot installer needs the worldserver stopped: offer to stop the server, and start it again after.
    const running = worldRunning(App.state.server);
    if (!await confirmDialog({
      title: b.installed ? t('bots.reinstallTitle', 'Update the bots?') : t('bots.installTitle', 'Install {name}?', { name: b.name }),
      body: esc(running ? t('bots.installRunning', 'The server is running: it is stopped first, the bots are updated, then the server starts again. Players online are disconnected for a few minutes. Your bot settings are kept.') : t('bots.installBody2', 'The installer of the bots shipped with the repack prepares the bot database. The worldserver must be stopped. Your bot settings are kept.')),
      confirm: running ? t('bots.stopAndGo', 'Stop the server and update') : t('bots.go', 'Go'),
    })) return;
    if (running) {
      toast(t('server.stoppingAll', 'Stopping the server…'));
      App.state.server = await App.api.stopService('all');
      App.refresh('server');
    }
    await installBotsNow();
    if (running) {
      toast(t('bots.restarting', 'Bots updated: starting the server again…'));
      App.state.server = await App.api.startService('all');
      App.refresh('server');
      toast(t('server.allGood', 'Everything is running'), 'success');
    }
    App.go('home');
  }, button),
  'backup-create': button => guard(async () => { const meta = await App.api.createBackup({ includeWorld: $('#backup-world')?.checked === true }); App.state.task = null; toast(t('backup.done', 'Backup saved ({size}).', { size: formatBytes(meta.size) }), 'success'); await loadBackups(); }, button),
  'backup-restore': button => guard(async () => {
    if (!await confirmDialog({ title: t('backup.restoreTitle', 'Restore this backup?'), body: esc(t('backup.restoreBody', 'Accounts, characters and bots go back to this date. Stop the worldserver first. The current state is saved just before.')), confirm: t('common.restore', 'Restore'), danger: true })) return;
    const result = await App.api.restoreBackup(button.dataset.name);
    App.state.task = null;
    toast(t('backup.restored', 'Backup restored. The state before is in {name}.', { name: result.safety }), 'success');
    await loadBackups();
  }, button),
  'backup-remove': button => guard(async () => {
    if (!await confirmDialog({ title: t('backup.removeTitle', 'Delete this backup?'), body: esc(button.dataset.name), confirm: t('common.remove', 'Remove'), danger: true })) return;
    await App.api.removeBackup(button.dataset.name);
    await loadBackups();
  }, button),
  'backup-folder': () => guard(() => App.api.openBackupsFolder()),
  'upgrade-pick': button => guard(async () => { const found = await App.api.chooseUpgradeFolder('new'); if (found) { App.state.upgradeFolder = found.path; App.refresh('server'); } }, button),
  'upgrade-run': button => guard(async () => {
    const s = App.state;
    const folder = ($('#upgrade-folder')?.value || '').trim();
    if (!folder) { toast(t('upgrade.chooseFolder', 'Choose a folder for the new version.')); return; }
    const options = { folder, migrate: $('#upgrade-migrate')?.checked !== false, bots: $('#upgrade-bots') ? $('#upgrade-bots').checked : false };
    if (!await confirmDialog({ title: t('upgrade.confirmTitle', 'Move to {version}?', { version: s.upgrade.release.version }), body: esc(t('upgrade.confirmBody', 'The server stops, the new version ({size}) is installed in {folder}, then your players are copied into it. Your current folder stays as it is.', { size: formatBytes(s.upgrade.release.bytes), folder })), confirm: t('upgrade.start', 'Start') })) return;
    s.upgradeLog = [];
    s.upgradeRunning = true;
    App.refresh('server');
    const result = await App.api.runUpgrade(options);
    Object.assign(s, { server: result.info, serverCheck: null, botsCheck: null, upgrade: null, upgradeFolder: '', conf: null, backups: null, verify: null, network: null });
    for (const warning of result.warnings) appendLog(`! ${warning}`);
    toast(t('upgrade.done', 'Done. Start the server to play on the new version.'), 'success');
    refreshUpdates();
    await loadUpgrade();
  }, button),
  'upgrade-cancel': () => guard(() => App.api.cancelUpgrade()),
  'upgrade-revert': button => guard(async () => {
    if (!await confirmDialog({ title: t('upgrade.revertTitle', 'Go back to the previous version?'), body: esc(t('upgrade.revertBody', 'The launcher uses the previous folder again, with its database as it was before the move. What players did since then stays in the new folder.')), confirm: t('upgrade.revert', 'Go back to it') })) return;
    Object.assign(App.state, { server: await App.api.revertUpgrade(), serverCheck: null, upgrade: null, conf: null, backups: null, verify: null, network: null });
    toast(t('upgrade.reverted', 'Back on the previous version.'), 'success');
    if (App.state.tab === 'verify') { Object.assign(App.state, { reinstall: null, reinstallDone: false }); await App.reloadAll(); return; }
    refreshUpdates();
    await loadUpgrade();
  }, button),
  'import-pick': button => guard(async () => { const found = await App.api.chooseUpgradeFolder('old'); if (found) { App.state.oldRepack = found; App.state.oldCheck = null; App.refresh('server'); } }, button),
  'import-check': button => guard(async () => { App.state.upgradeLog = []; const result = await App.api.migrateFrom({ from: App.state.oldRepack.path, check: true }); App.state.oldCheck = result.summary; App.refresh('server'); }, button),
  'import-run': button => guard(async () => {
    const replacing = App.state.oldCheck?.new?.characters > 0;
    if (!await confirmDialog({ title: t('import.confirmTitle', 'Copy the players of the old server?'), body: esc(replacing ? t('import.replace', 'This server already has {n} characters: they are REPLACED by the old ones (a backup is made first).', { n: App.state.oldCheck.new.characters }) : t('import.body', 'Accounts, characters and bots are copied into this server. A backup of this server is made first.')), confirm: t('import.run', 'Copy into this server'), danger: replacing })) return;
    App.state.upgradeLog = [];
    const result = await App.api.migrateFrom({ from: App.state.oldRepack.path, force: replacing });
    toast(t('import.done', 'Done: {accounts} accounts, {characters} characters.', { accounts: result.summary.result?.accounts ?? '?', characters: result.summary.result?.characters ?? '?' }), 'success');
    App.state.oldCheck = null;
    App.refresh('server');
  }, button),
  'conf-reset': button => guard(async () => {
    await App.api.saveServerSettings([{ file: button.dataset.file, key: button.dataset.key, reset: true }], confRealm());
    delete App.state.pending[pendingKey(button.dataset.file, button.dataset.key)];
    toast(t('realms.resetDone', 'Back to the value of Conquest of Azeroth.'), 'success');
    await loadConf();
  }, button),
  'conf-save': button => guard(() => saveConf(false), button),
  'conf-save-restart': button => guard(() => saveConf(true), button),
  'conf-discard': () => { App.state.pending = {}; App.refresh('server'); },
  'conf-history': button => guard(async () => {
    const list = await App.api.serverSettingsBackups();
    const when = id => { const m = /^(\d{4})(\d{2})(\d{2})-(\d{2})(\d{2})(\d{2})/.exec(id); return m ? formatDate(`${m[1]}-${m[2]}-${m[3]}T${m[4]}:${m[5]}:${m[6]}Z`, true) : id; };
    dialog.open(`${dialog.header(t('conf.history', 'History'), t('conf.historySub', 'A copy of each file is kept before every change'))}<div class="dialog-content">${list.length ? `<div class="history-list">${list.map(item => `<div class="history-row"><div><strong>${esc(when(item.id))}</strong><small>${esc(item.files.map(file => file.split('/').pop()).join(', '))}</small></div><button class="button ghost small" data-action="conf-restore" data-id="${esc(item.id)}">${esc(t('conf.putBack', 'Put back'))}</button></div>`).join('')}</div>` : emptyState('book', t('conf.noHistory', 'No change yet'), '')}</div>`, 'wide');
  }, button),
  'conf-restore': button => guard(async () => { await App.api.restoreServerSettings(button.dataset.id); dialog.close(); App.state.pending = {}; toast(t('conf.restored', 'Settings put back. They apply at the next start.'), 'success'); await loadConf(); }, button),
  'fresh-world': button => guard(async () => {
    const conf = App.state.conf;
    const realm = confRealm();
    const recipe = conf.recipes.find(item => item.id === (button.dataset.id || 'fresh-level-1'));
    const xpSetting = conf.settings.find(item => item.key === 'AiPlayerbot.RandomBotXPRate');
    const steps = recipe.id === 'fresh-level-1' ? '' : `${loc(recipe.summary)} ${t('fresh.stepsShort', 'The launcher saves these settings, stops the server, makes a backup, deletes the random bots and starts the server again. A few minutes.')}`;
    const choice = await freshWorldDialog(recipe.changes['AiPlayerbot.RandomBotXPRate'] || xpSetting?.value, loc(recipe.title), steps);
    if (!choice) return;
    // The settings alone: prepared like any recipe, saved with Save (the bots already there keep their level).
    if (choice.settingsOnly) { prepareRecipe({ ...recipe, changes: { ...recipe.changes, ...(xpSetting ? { 'AiPlayerbot.RandomBotXPRate': choice.xp } : {}) } }); return; }
    // The settings first (with whatever else was being changed), then stop, remake the bots, start again.
    const changes = { ...recipe.changes, ...(xpSetting ? { 'AiPlayerbot.RandomBotXPRate': choice.xp } : {}) };
    for (const [key, value] of Object.entries(changes)) {
      const setting = conf.settings.find(item => item.key === key);
      if (setting) App.state.pending[pendingKey(setting.file, key)] = { file: setting.file, key, value, kind: setting.kind };
    }
    const release = holdDialog(t('fresh.running', 'Remaking the world'), t('fresh.runningBody2', 'Settings saved, server stopped, backup made, random bots deleted, server started again: a few minutes. Keep the launcher open.'));
    try {
      await App.api.saveServerSettings(Object.values(App.state.pending), realm);
      App.state.pending = {};
      // The bots deleted cannot come back: the databases are saved first (the realms' own ones too).
      if (realm) { await App.api.realmsStop(realm).catch(() => {}); await App.api.createBackup({ label: 'fresh-world' }); await App.api.realmsPurge(realm); await App.api.realmsStart(realm); }
      else { App.state.server = await App.api.stopService('all'); await App.api.createBackup({ label: 'fresh-world' }); await App.api.purgeBots(); App.state.server = await App.api.startService('all'); }
    } finally { release(); await loadConf(); }
    toast(t('fresh.done', 'Fresh world: the bots are being made again at level 1.'), 'success');
  }, button),
  'profile-export': button => guard(async () => {
    if (Object.keys(App.state.pending).length) { toast(t('profile.saveFirst', 'Save or discard your changes first: the profile holds the saved values.'), 'error'); return; }
    const result = await App.api.exportProfile();
    if (result) toast(t('profile.exported', 'Profile saved: {n} value(s) in {file}.', { n: result.count, file: result.file }), 'success');
  }, button),
  'profile-import': button => guard(() => importProfileDialog(), button),
  'conf-recipe': button => {
    const recipe = App.state.conf.recipes.find(item => item.id === button.dataset.id);
    // Fresh world asks at once whether the bots already there are remade too (otherwise nothing shows in game).
    if (recipe.fresh && freshWorldRow(App.state.conf)) { App.actions['fresh-world'](button); return; }
    prepareRecipe(recipe);
  },
});
async function importProfileDialog() {
  const profile = await App.api.importProfile();
  if (!profile) return;
  if (!App.state.confIndex) App.state.confIndex = await App.api.serverSettingsIndex();
  const index = App.state.confIndex;
  const conf = App.state.conf;
  const unquote = text => String(text).replace(/^"(.*)"$/, '$1');
  const changes = [];
  const missing = [];
  for (const item of profile.settings) {
    const entry = index.find(row => row.file === item.file && row.key === item.key);
    if (!entry || entry.locked) { missing.push(item.key); continue; }
    const value = entry.kind === 'quoted' ? unquote(item.value) : item.value;
    if (String(entry.value).trim() !== String(value).trim()) changes.push({ ...entry, value, from: entry.value });
  }
  const label = entry => { const curated = conf.settings.find(setting => setting.file === entry.file && setting.key === entry.key); return curated ? loc(curated.label) : entry.key; };
  const rows = changes.slice(0, 200).map(entry => `<li><strong>${esc(label(entry))}</strong> <span class="muted">${esc(entry.file)}</span><br><code>${esc(entry.from)}</code> → <code>${esc(entry.value)}</code></li>`).join('');
  const body = `<p>${esc(t('profile.importIntro', '{name}: {n} value(s) differ from this server. They are prepared, not saved: check them, then Save.', { name: profile.name, n: changes.length }))}</p>${changes.length ? `<ul class="profile-diff">${rows}</ul>` : ''}${missing.length ? `<p class="muted small">${esc(t('profile.importMissing', '{n} setting(s) of the profile do not exist on this server and are left out.', { n: missing.length }))}</p>` : ''}`;
  if (!changes.length) { toast(t('profile.importSame', 'This profile has the same values as this server: nothing to change.'), 'success'); return; }
  if (!await confirmDialog({ title: t('profile.importTitle', 'Import this profile?'), body, confirm: t('profile.importGo', 'Prepare these values') })) return;
  for (const entry of changes) App.state.pending[pendingKey(entry.file, entry.key)] = { file: entry.file, key: entry.key, value: entry.value, kind: entry.kind };
  if (profile.network) await App.api.saveNetwork(profile.network).catch(() => {});
  App.refresh('server');
  toast(t('profile.imported', '{n} value(s) prepared: check them, then Save.', { n: changes.length }));
}

function prepareRecipe(recipe) {
  {
    let changed = 0;
    for (const [key, value] of Object.entries(recipe.changes)) {
      const setting = App.state.conf.settings.find(item => item.key === key);
      if (!setting) continue;
      if (String(setting.value).trim() === value) delete App.state.pending[pendingKey(setting.file, key)];
      else { App.state.pending[pendingKey(setting.file, key)] = { file: setting.file, key, value, kind: setting.kind }; changed++; }
    }
    App.refresh('server');
    // Nothing to change: said so, instead of asking to save values already in place.
    if (!changed) toast(t('conf.alreadySet', '"{name}": these values are already in place, nothing to save.', { name: loc(recipe.title) }), 'success');
    else toast(t('conf.prepared', '"{name}" prepared: check the values, then save.', { name: loc(recipe.title) }));
  }
}

// The auction house in plain words: seven choices, written as the few keys of mod_ahbot.conf they stand for.
async function ahbotDialog(realm) {
  const data = await App.api.ahbotSettings(realm);
  const v = data.values;
  const option = (value, label, current) => `<option value="${value}" ${current === value ? 'selected' : ''}>${esc(label)}</option>`;
  const custom = current => current === 'custom' ? option('custom', t('ah.custom', 'As written in the file'), current) : '';
  const row = (label, help, control) => `<div class="ah-row"><div><strong>${esc(label)}</strong>${help ? `<small>${esc(help)}</small>` : ''}</div>${control}</div>`;
  const priceNote = price => price > 68 ? t('ah.priceWarn', 'Above 68 %, a player can buy from the seller bot and sell back to the buyer at a profit.') : '';
  dialog.open(`${dialog.header(t('ah.title', 'Auction house settings'), realm ? realmTitle(realm) : '')}<div class="dialog-content ah-settings">
    ${realm ? `<p class="muted small">${esc(t('ah.realmHint', 'Only what you change here is kept for this realm; the rest follows Conquest of Azeroth.'))}</p>` : ''}
    ${row(t('ah.buyer', 'The buyer buys your auctions'), '', `<label class="switch-check"><input type="checkbox" id="ah-buyer" ${v.buyer ? 'checked' : ''}></label>`)}
    ${row(t('ah.pace', 'Buying pace'), t('ah.paceHint', 'How often the buyer looks at the auctions, and how many it may buy each time.'), `<select id="ah-pace">${option('slow', t('ah.slow', 'Slow'), v.pace)}${option('normal', t('ah.normal', 'Normal'), v.pace)}${option('fast', t('ah.fast', 'Fast'), v.pace)}${custom(v.pace)}</select>`)}
    ${row(t('ah.price', 'Price paid'), t('ah.priceHint', 'How much of its estimate the buyer pays. At 65 % or less nobody can buy from the seller bot and sell back to the buyer at a profit; above that it becomes possible.'), `<div class="ah-range"><input type="range" id="ah-price" min="50" max="100" step="1" value="${v.price}"><output id="ah-price-out">${v.price} %</output></div>`)}
    <p class="ah-warn" id="ah-price-warn" ${priceNote(v.price) ? '' : 'hidden'}>${icon('warning')}<span>${esc(priceNote(69))}</span></p>
    ${row(t('ah.coaPrices', 'Prices of the CoA auction house'), t('ah.coaPricesHint', 'Prices taken from the live CoA auction house for about 3 800 items; otherwise the module\'s own estimate (much lower for green gear).'), `<label class="switch-check"><input type="checkbox" id="ah-coa" ${v.coaPrices ? 'checked' : ''}></label>`)}
    ${row(t('ah.perSeller', 'Purchases per seller and per day'), t('ah.perSellerHint', '0 = no limit. Keeps one player from selling everything to the buyer.'), `<input type="number" id="ah-seller" min="0" max="50" step="1" value="${v.perSeller}">`)}
    ${data.instantKnown ? row(t('ah.instant', 'Sale paid at once'), t('ah.instantHint', 'When the buyer bids on your auction, the auction ends at once and the gold reaches your mailbox now, instead of 12 to 48 hours later.'), `<label class="switch-check"><input type="checkbox" id="ah-instant" ${v.instant !== false ? 'checked' : ''}></label>`) : ''}
    ${row(t('ah.size', 'Size of the auction house'), t('ah.sizeHint', 'How many auctions the seller bot keeps up on each side.'), `<select id="ah-size">${option('small', t('ah.small', 'Small'), v.size)}${option('normal', t('ah.normal', 'Normal'), v.size)}${option('large', t('ah.large', 'Large'), v.size)}${custom(v.size)}</select>`)}
  </div><footer class="dialog-foot"><button class="button ghost" data-action="dialog-close">${esc(t('common.cancel', 'Cancel'))}</button><button class="button primary" data-action="ahbot-save" data-key="${esc(realm)}">${esc(t('common.save', 'Save'))}</button></footer>`, 'form');
  $('#ah-price').addEventListener('input', event => { const value = Number(event.target.value); $('#ah-price-out').textContent = `${value} %`; $('#ah-price-warn').hidden = value <= 68; });
}
App.actions['ahbot-save'] = button => guard(async () => {
  const values = { buyer: $('#ah-buyer').checked, pace: $('#ah-pace').value, price: Number($('#ah-price').value), coaPrices: $('#ah-coa').checked, perSeller: Number($('#ah-seller').value), instant: $('#ah-instant') ? $('#ah-instant').checked : true, size: $('#ah-size').value };
  const result = await App.api.ahbotSave(values, button.dataset.key || '');
  dialog.close();
  toast(result.reloaded ? t('ah.applied', 'Settings applied: the auction house uses them now.') : result.running ? t('ah.savedRestart', 'Settings saved: they apply at the next start (the world did not answer the reload).') : t('ah.saved', 'Settings saved: they apply at the next start of the server.'), 'success');
}, button);

async function saveConf(restart) {
  const realm = confRealm();
  const result = await App.api.saveServerSettings(Object.values(App.state.pending), realm);
  App.state.pending = {};
  toast(result.written.length ? t('conf.savedFiles', 'Saved in {files}.', { files: result.written.join(', ') }) : t('conf.nothing', 'Nothing changed.'), 'success');
  if (restart && realm) {
    await App.api.realmsStop(realm);
    await App.api.realmsStart(realm);
    toast(t('realms.restarted', 'The realm restarted with the new settings.'), 'success');
  } else if (restart) {
    App.state.server = await App.api.stopService('all');
    App.state.server = await App.api.startService('all');
    toast(t('conf.restarted', 'The server restarted with the new settings.'), 'success');
  }
  await loadConf();
}

// Manastorm's client files: install them in the chosen game (zip of the signed feed), download the zip, or cancel.
// When switching the module on, "install" and "download" both go on with the switch.
function manastormClientDialog(switching) {
  const entry = App.state.feed?.manastormClient;
  const canInstall = !!(entry?.sha256 && entry.bytes && App.state.addon?.client);
  return new Promise(resolve => {
    const buttons = [
      `<button class="button ghost" data-choice="cancel">${esc(t('common.cancel', 'Cancel'))}</button>`,
      entry?.url ? `<button class="button ghost" data-choice="zip">${icon('download')}${esc(t('modules.manastormZip', 'Download zip'))}</button>` : '',
      canInstall ? `<button class="button primary" data-choice="install">${icon('check')}${esc(t('modules.manastormInstall', 'Install client patch'))}</button>` : '',
      switching && !entry?.url ? `<button class="button primary" data-choice="go">${esc(t('modules.on', 'Switch on'))}</button>` : '',
    ].join('');
    const where = canInstall ? t('modules.manastormWhere', 'Your game: {path}', { path: App.state.addon.client }) : t('modules.manastormGm', 'Without it, a GM can still start a run with .manastorm start 1, without the native window.');
    dialog.open(`${dialog.header(t('modules.manastormTitle', 'Manastorm needs updated client files'))}<div class="dialog-content"><p>${esc(t('modules.manastormBody2', 'Manastorm needs the up-to-date game client of the official Ascension PTR launcher: its patch-B.MPQ holds the Manastorm window. Update your game with that launcher, then restart it. Every player of your server needs it.'))}</p><p class="muted small">${esc(where)}</p></div><footer class="dialog-foot">${buttons}</footer>`, 'small');
    const element = $('#dialog');
    const done = value => { element.removeEventListener('click', onClick); element.removeEventListener('close', onClose); dialog.close(); resolve(value); };
    const onClick = async event => {
      const choice = event.target.closest('[data-choice]')?.dataset.choice;
      if (!choice) return;
      if (choice === 'cancel') return done(false);
      if (choice === 'zip') { App.api.openFeedLink('manastormClient').catch(() => {}); return done(switching); }
      if (choice === 'go') return done(true);
      const files = await guard(() => App.api.modulesManastormClient(), event.target.closest('button'));
      if (!files) return;
      toast(t('modules.manastormInstalled', '{n} Manastorm file(s) installed in your game: restart the game.', { n: files.length }), 'success');
      done(switching);
    };
    const onClose = () => { if (!element.open) done(false); };
    element.addEventListener('click', onClick);
    element.addEventListener('close', onClose, { once: true });
  });
}

// The Enchanter NPC: its tiers (60 always in) and its prices, saved as soon as changed.
document.addEventListener('change', event => {
  const box = event.target.closest?.('[data-enchanter-tier]');
  const cost = event.target.closest?.('[data-enchanter-cost]');
  if (!box && !cost) return;
  const saved = () => { toast(t('modules.restartNeeded', 'Saved: it applies at the next start of the server.'), 'success'); App.render(); };
  if (box) {
    const list = [...document.querySelectorAll('[data-enchanter-tier]')].filter(item => item.checked).map(item => item.dataset.enchanterTier);
    guard(async () => { App.state.modules = await App.api.modulesEnchanterTiers(list); saved(); });
  } else guard(async () => { App.state.modules = await App.api.modulesEnchanterCost(cost.dataset.enchanterCost, Number(cost.value)); saved(); });
});

// Difficulties not open yet (none: the user validated Heroic and Mythic on 24/10).
const DUNGEON_LOCKED = [];
document.addEventListener('change', event => {
  const box = event.target.closest?.('[data-dungeon-mode]');
  if (!box) return;
  const list = [...document.querySelectorAll('[data-dungeon-mode]')].filter(item => item.checked && !DUNGEON_LOCKED.includes(item.dataset.dungeonMode)).map(item => item.dataset.dungeonMode);
  if (!list.length) { box.checked = true; toast(t('modules.dungeonKeepOne', 'Keep at least one difficulty.'), 'error'); return; }
  guard(async () => { App.state.modules = await App.api.modulesDungeonDifficulties(list); toast(t('modules.restartNeeded', 'Saved: it applies at the next start of the server.'), 'success'); App.render(); });
});
