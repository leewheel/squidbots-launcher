'use strict';
// The only bridge between the page and the system: a fixed list of calls, checked again by main.cjs.
const { contextBridge, ipcRenderer } = require('electron');

async function call(channel, ...args) {
  const result = await ipcRenderer.invoke(channel, ...args);
  if (!result.ok) {
    const error = new Error(result.error);
    if (result.code) error.code = result.code;
    if (result.folders) error.folders = result.folders;
    throw error;
  }
  return result.value;
}

function on(channel) {
  return callback => {
    const listener = (_event, payload) => callback(payload);
    ipcRenderer.on(channel, listener);
    return () => ipcRenderer.removeListener(channel, listener);
  };
}

contextBridge.exposeInMainWorld('launcher', Object.freeze({
  bootstrap: () => call('bootstrap'),
  //By leewheel 2026年11月7日 端口检查：启动时扫所有服务端口，被别的程序占着就报错并给「强制关闭」按钮
  portsScan: () => call('ports:scan'),
  portsKill: port => call('ports:kill', Number(port)),
  //By leewheel 2026年11月16日 「By Me Some Token」弹窗的二维码（主进程实时生成，返回 PNG data URL）
  tokenQr: () => call('token:qr'),
  //By leewheel 2026年11月17日 「可以」之后出的收款码（wxp:// 微信个人收款码）
  tokenPay: () => call('token:pay'),
  //End By leewheel
  window: action => call('window', action),
  saveSettings: patch => call('settings:save', patch),
  probeRealm: () => call('realm:probe'),
  clientInfo: () => call('client:info'),
  locateClient: () => call('client:locate'),
  chooseInstall: () => call('client:chooseInstall'),
  checkClient: force => call('client:check', force === true),
  updateClient: force => call('client:update', force === true),
  pauseClient: () => call('client:pause'),
  setComponents: choice => call('client:components', choice),
  openClientFolder: () => call('client:openFolder'),
  settingsBackups: () => call('client:settingsBackups'),
  backupGameSettings: () => call('client:backupSettings'),
  restoreGameSettings: id => call('client:restoreSettings', id),
  clearGameCache: () => call('client:clearCache'),
  launch: () => call('game:launch'),
  addons: force => call('addons:list', force === true),
  installAddons: (ids, replaceManual) => call('addons:install', ids, replaceManual === true),
  uninstallAddon: id => call('addons:uninstall', id),
  openAddonsFolder: () => call('addons:openFolder'),
  serverInfo: () => call('repack:info'),
  peekUpdates: () => call('updates:peek'),
  news: () => call('news:list'),
  verify: deep => call('verify:run', deep === true),
  verifyFix: id => call('verify:fix', id),
  copyVersions: () => call('verify:versions'),
  //By leewheel 2026-11-03 服务端 / 客户端更新（GitHub releases）
  releaseCheck: () => call('release:check'),
  //By leewheel 2026年11月8日 机器人名字前缀：读当前值 / 写新值（存 acore_world.coa_bot_settings）
  botsPrefix: () => call('bots:prefix'),
  botsPrefixSet: value => call('bots:prefix:set', value),
  //By leewheel 2026年11月8日 忽略某个版本：横幅上的「忽略」按钮用它，写进设置后不再提示这一个版本
  releaseIgnore: version => call('release:ignore', version),
  //By leewheel 2026-11-03 国度"设置"上的数字：这个国度单独改过哪些设置
  realmChanged: key => call('realm:changed', key),
  //By leewheel 2026-11-03 主页底部的 worldserver 日志面板（第二个参数是国度 key，空＝主服）
  serverLog: (realm, lines) => call('server:log', realm, lines),
  releaseHistory: () => call('release:history'),
  releaseApply: options => call('release:apply', options),
  //By leewheel 2026-11-05 按发布顺序依次补齐所有缺失补丁
  releaseApplyAll: options => call('release:applyAll', options),
  //By leewheel 2026年11月6日 强制更新：用本地 CoA-Update-*.zip 直接重装（跳过版本比较，GitHub 没资产也能修）
  releaseLocalZip: options => call('release:localZip', options),
  releaseLocalPick: () => call('release:localPick'),
  //By leewheel 2026年11月6日 镜像测速（返回速度排行，最好的一条在 best）
  mirrorSpeedtest: () => call('mirrors:speedtest'),
  //By leewheel 2026年11月6日 打开数据库导入日志（逐条 OK/FAIL，多次更新追加在同一文件）
  releaseSqlLog: () => call('release:sqlLog'),
  //By leewheel 2026年11月6日 强制更新 = 从 GitHub 重新下载安装（本地包是另一个按钮）
  releaseForceRemote: options => call('release:forceRemote', options),
  //By leewheel 2026年11月8日 列出 GitHub 上所有可装的补丁，供“强制更新”挑选装到哪一版
  releaseList: () => call('release:list'),
  //End By leewheel
  //By leewheel 2026年11月5日 更新状态由主进程记着：界面重开后先查它，避免重复点“开始更新”
  releaseState: () => call('release:state'),
  //By leewheel 2026年11月6日 强制更新检查（本机版本低于仓库策略里的 minVersion 就必须更新）
  forceCheck: () => call('force:check'),
  //By leewheel 2026年11月5日 关掉数据库自动更新（worldserver/authserver/playerbots 三个 EnableDatabases）
  dbUpdatesOff: () => call('repack:dbUpdatesOff'),
  //By leewheel 2026年11月5日 游戏内时间（configs\modules\coa.conf 的 CoA.Clock.*）
  getClock: () => call('clock:get'),
  setClock: options => call('clock:set', options),
  //By leewheel 2026年11月6日 BUG 反馈：预览环境、选截图、提交（product 固定 COA）
  bugReportPreview: () => call('bugreport:preview'),
  pickBugScreenshots: () => call('bugreport:pickScreenshots'),
  submitBugReport: options => call('bugreport:submit', options),
  onBugReportProgress: on('bugreport:progress'),
  //By leewheel 2026年11月5日 复制文本 / 打开文件（更新失败时要能把错误发出来）
  copyText: text => call('clipboard:write', text),
  openPath: target => call('shell:openPath', target),
  releaseCancel: () => call('release:cancel'),
  //By leewheel 2026年11月4日 启动器每次运行会自动查更新，结果通过这个事件推给首页
  releaseAutoCheck: () => call('release:autoCheck'),
  onReleaseAvailable: on('release:available'),
  normalizeLayout: () => call('layout:normalize'),
  readLayoutReport: () => call('layout:report'),
  onReleaseProgress: on('release:progress'),
  openUrl: url => call('shell:open', url),
  dashboardStatus: () => call('dashboard:status'),
  startDashboard: () => call('dashboard:start'),
  stopDashboard: () => call('dashboard:stop'),
  openDashboard: realm => call('dashboard:open', realm),
  //By leewheel 2026年12月2日 首页「机器人面板」页签：要一个能在启动器里直接嵌的地址
  dashboardEmbed: realm => call('dashboard:embed', realm),
  //End By leewheel
  //By leewheel 2026年12月2日 首页「COA 数据信息」卡片：问一次资料站是否随启动器装好了
  coaData: () => call('coa:data'),
  //End By leewheel
  chooseServer: () => call('repack:choose'),
  instances: () => call('instance:list'),
  feed: () => call('feed:get'),
  openFeedLink: kind => call('feed:open', kind),
  onFeed: on('feed:update'),
  notes: () => call('notes:list'),
  openNote: index => call('notes:open', index),
  updateState: () => call('update:state'),
  updateRefresh: () => call('update:refresh'),
  updateRun: () => call('update:run'),
  updateCancel: () => call('update:cancel'),
  updateUndo: mode => call('update:undo', mode),
  updateUndoInfo: () => call('update:undoInfo'),
  updateReport: () => call('update:report'),
  updatePickClient: () => call('update:pickClient'),
  gamePlay: options => call('game:play', options),
  //By leewheel 2026年11月6日 按系统分辨率刷新 Config.wtf 的 gxResolution
  gameResolution: () => call('game:resolution'),
  charsList: () => call('chars:list'),
  charsExport: name => call('chars:export', name),
  charsImport: account => call('chars:import', account),
  //By leewheel 2026年12月7日 角色转服：列角色 / 预览 / 执行 / 列备份 / 恢复
  transferRealmList: username => call('transfer:realmList', username),
  transferPlan: options => call('transfer:plan', options),
  transferRun: options => call('transfer:run', options),
  transferList: () => call('transfer:list'),
  transferRestore: file => call('transfer:restore', file),
  onTransferProgress: on('transfer:progress'),
  addonStatus: () => call('addon:status'),
  liveStats: () => call('live:stats'),
  forceStopWorld: () => call('live:forceStopWorld'),
  modulesStatus: () => call('modules:status'),
  openSource: id => call('source:open', id),
  modulesSquidbots: on => call('modules:squidbots', on),
  modulesAhbot: on => call('modules:ahbot', on),
  modulesDungeon: on => call('modules:dungeonclear', on),
  modulesDungeonDifficulties: list => call('modules:dungeonDifficulties', list),
  modulesEnchanter: on => call('modules:enchanter', on),
  modulesEnchanterTiers: list => call('modules:enchanterTiers', list),
  modulesEnchanterCost: (tier, gold) => call('modules:enchanterCost', { tier, gold }),
  modulesAhbotEmpty: () => call('modules:ahbotEmpty'),
  modulesManastorm: on => call('modules:manastorm', on === true),
  modulesRotation: on => call('modules:rotation', on === true),
  modulesManastormClient: () => call('modules:manastormClient'),
  modulesMultirace: options => call('modules:multirace', options),
  modulesCustomCharacters: () => call('modules:customCharacters'),
  modulesMultiracePlan: on => call('modules:multiracePlan', on),
  modulesClientPatch: on => call('modules:clientPatch', on),
  consoleRun: (command, realm) => call('console:run', command, realm || ''),
  sqlRun: (query, allowChanges) => call('sql:run', query, allowChanges === true),
  addonSetup: useSuggested => call('addon:setup', useSuggested),
  addonInstall: () => call('addon:install'),
  addonRealmlist: () => call('addon:realmlist'),
  addonAuto: () => call('addon:auto'),
  updateClearClient: () => call('update:clearClient'),
  updateOpenLog: () => call('update:openLog'),
  onUpdateState: on('update:state'),
  onComponents: on('components:state'),
  onRepackNotice: on('repack:notice'),
  componentsState: () => call('components:state'),
  componentsRefresh: () => call('components:refresh'),
  componentsInstall: name => call('components:install', name),
  onUpdateEvent: on('update:event'),
  downloadInstall: () => call('repack:downloadInstall'),
  downloadCancel: () => call('repack:downloadCancel'),
  onImport: on('repack:import'),
  assembleRun: () => call('assemble:run'),
  assembleRefresh: options => call('assemble:refreshData', options),
  assembleMmapsRebuild: () => call('assemble:mmapsRebuild'),
  assembleMmapsUpdate: () => call('assemble:mmapsUpdate'),
  assembleKeepClient: () => call('assemble:keepClient'),
  restartServer: () => call('repack:restartAll'),
  assembleStatus: () => call('assemble:status'),
  assembleMmaps: () => call('assemble:mmaps'),
  assembleMmapsPause: () => call('assemble:mmapsPause'),
  onAssemble: on('assemble:progress'),
  networkInfo: () => call('network:get'),
  saveNetwork: value => call('network:save', value),
  openFirewall: () => call('network:firewall'),
  createInstance: options => call('instance:create', options),
  switchInstance: folder => call('instance:switch', folder),
  forgetInstance: folder => call('instance:forget', folder),
  checkServer: force => call('repack:check', force === true),
  updateServer: force => call('repack:update', force === true),
  pauseServer: () => call('repack:pause'),
  startService: id => call('repack:start', id),
  stopService: id => call('repack:stop', id),
  realmsStatus: () => call('realms:status'),
  realmsCreate: (key, options) => call('realms:create', key, options || {}),
  realmsStart: key => call('realms:start', key),
  realmsStop: key => call('realms:stop', key),
  realmsOptions: (key, options) => call('realms:options', key, options || {}),
  //By leewheel 2026年11月9日 省电模式开关（国度无人 10 分钟后机器人休眠）
  realmsEco: (key, on) => call('realms:eco', key, on === true),
  realmsOpenLogs: key => call('realms:openLogs', key),
  realmsPurge: (key, options) => call('realms:purge', key, options || {}),
  //By leewheel 2026年11月19日 国度备份 / 恢复 / 重置世界
  realmsBackups: key => call('realms:backups', key),
  realmsBackup: key => call('realms:backup', key),
  realmsReset: (key, typedName) => call('realms:reset', key, typedName),
  realmsRestore: (key, file) => call('realms:restore', key, file),
  realmsDisable: (key, off) => call('realms:disable', key, off === true),
  realmsModules: key => call('realms:modules', key),
  realmsMemory: key => call('realms:memory', key),
  realmsModule: (key, id, state) => call('realms:module', key, id, state),
  onRealmsProgress: on('realms:progress'),
  onRealmsFailed: on('realms:failed'),
  serviceLog: id => call('repack:tail', id),
  createGameAccount: (name, password, gm) => call('repack:account', name, password, gm === true),
  setAccountPassword: (name, password) => call('repack:accountPassword', name, password),
  openServerFolder: () => call('repack:openFolder'),
  purgeBots: () => call('repack:purgeBots'),
  openLogs: () => call('repack:openLogs'),
  checkBots: force => call('bots:check', force === true),
  installBots: () => call('bots:install'),
  serverSettings: realm => call('srvconf:overview', realm || ''),
  saveServerSettings: (changes, realm) => call('srvconf:save', changes, realm || ''),
  serverSettingsBackups: () => call('srvconf:backups'),
  serverSettingsIndex: () => call('srvconf:index'),
  exportProfile: () => call('srvconf:exportProfile'),
  importProfile: () => call('srvconf:importProfile'),
  restoreServerSettings: id => call('srvconf:restore', id),
  backups: () => call('backup:list'),
  createBackup: options => call('backup:create', options),
  restoreBackup: name => call('backup:restore', name),
  removeBackup: name => call('backup:remove', name),
  openBackupsFolder: () => call('backup:openFolder'),
  upgradeState: () => call('upgrade:state'),
  prepareUpgrade: () => call('upgrade:prepare'),
  chooseUpgradeFolder: purpose => call('upgrade:chooseFolder', purpose),
  migrateFrom: options => call('upgrade:migrate', options),
  runUpgrade: options => call('upgrade:run', options),
  cancelUpgrade: () => call('upgrade:cancel'),
  revertUpgrade: () => call('upgrade:revert'),
  reinstallPrepare: () => call('reinstall:prepare'),
  reinstallRun: () => call('reinstall:run'),
  reinstallRemoveOld: () => call('reinstall:removeOld'),
  supportReport: () => call('support:report'),
  openDiscord: () => call('link:discord'),
  openBaseClient: () => call('link:baseClient'),
  checkLauncher: force => call('launcher:check', force === true),
  //By leewheel 2026年11月9日 自更新：忽略这个版本 / 取消下载
  skipLauncher: () => call('launcher:skip'),
  cancelLauncher: () => call('launcher:cancel'),
  //By leewheel 2026年11月9日 服务起不来时弹窗用：读完整诊断（端口归属、日志尾部、退出码、建议）
  serverDiagnose: () => call('server:diagnose'),
  achievementsSize: () => call('maintenance:achievementsSize'),
  achievementsClean: () => call('maintenance:achievements'),
  whatsNewSeen: () => call('whatsnew:seen'),
  ahbotSettings: realm => call('ahbot:settings', realm),
  cardsGet: () => call('cards:get'),
  cardsSave: value => call('cards:save', value),
  ahbotSave: (values, realm) => call('ahbot:save', values, realm),
  //By leewheel 20261202 修复 bug_160：语言模型（CoA Mind）设置的读写
  mindSettings: () => call('mind:settings'),
  mindSave: values => call('mind:save', values),
  //End By leewheel
  //By leewheel 20261202 引入上游 0.5.3：旧更新备份的查看与清理（每份约 15 GB，堆满会让更新失败）
  oldBackups: () => call('update:oldBackups'),
  freeBackups: () => call('update:freeBackups'),
  //End By leewheel
  notifyTest: () => call('notify:test'),
  archiveCrashes: () => call('verify:archiveCrashes'),
  cleanLogs: () => call('verify:cleanLogs'),
  installLauncher: () => call('launcher:install'),
  onClientProgress: on('client:progress'),
  onServerProgress: on('repack:progress'),
  onBotsProgress: on('bots:progress'),
  onServices: on('repack:services'),
  onUpgrade: on('server:upgrade'),
  onServerTask: on('server:task'),
  onAddonProgress: on('addons:progress'),
  onLauncherUpdate: on('launcher:update'),
  //By leewheel 2026年11月9日 服务启动失败：主页据此立刻弹出「为什么起不来」按钮，不用等玩家去翻日志
  onServerFailed: on('server:failed'),
  onGameExit: on('game:exit'),
  //By leewheel 2026-11-03 关闭流程：窗口留在前台显示"正在停止服务器"
  onClosing: on('closing'),
  debugClose: () => call('debug:close'),
}));
