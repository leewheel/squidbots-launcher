/* The pages of the server's owner, on this PC only (never in the public copy): the health of the realm's
   worldserver, its auction house, and the game master tools. Each page reads the realm chosen in the side bar.
   Reads /api/perf, /api/market and /api/gm (squidbots.py), which add ?realm= through dashboard.js. */

const SERVER_WORDS = {
  en: {
    srvTick: "Server tick", srvTickFoot: "mean of the last updates", srvPlayers: "Players online",
    srvBots: "Bots online", srvRam: "Memory", srvRamFoot: m => "peak today " + m, srvCpu: "Processor",
    srvCpuFoot: (core, machine) => core + " of one core · " + machine + " of the PC", srvCrashes: "Crashes, 24 h",
    srvCrashesFoot: last => (last ? "last " + last : "none"), srvUptime: "Up for", srvVersion: v => (v.bots ? "CoA Bots " + v.bots : "repack of " + v.repack) + (v.core ? ", core " + v.core : "") + (v.built ? ", built " + v.built : ""), srvStopped: "This realm is not running.",
    srvStarting: "The realm is starting: the world opens in a moment.",
    srvConsoleOff: "The world console does not answer: tick and players are unknown. ",
    srvHealth: "Health", srvCharts: "Over time", srvDay: "24 hours", srvWeek: "7 days", srvEvents: "Events",
    srvNoEvents: "Nothing yet: starts, stops and crash reports appear here.", srvEventKinds: { start: "Started", stop: "Stopped", crash: "Crash report", down: "Went down on its own (crash)", gone: "Stopped, not from this page (launcher, console, or a crash without a report)" },
    srvChartTick: "Tick (ms)", srvChartBots: "Bots online", srvChartPlayers: "Players online", srvChartRam: "Memory (MB)", srvChartCpu: "Processor (% of one core)",
    srvWaiting: "The first points arrive within a minute; the curves fill as the realm runs.",
    srvSampling: s => "measured every " + s + " s, without asking the database",
    /* private:start */srvOff: "Measuring is off (monitorEvery = 0 in dashboard.json): only the state of the moment is shown.",/* private:end */
    hintGood: "All good: the world updates smoothly.",
    hintTick: t => "The world takes " + t + " ms per update: the game feels sluggish above 150 ms. Fewer bots (Bot settings) or a realm stopped helps.",
    hintTickWarn: t => "The tick is " + t + " ms: playable, but the server is busy.",
    hintRam: (gb, gain) => "Memory went from " + gb + " up by " + gain + " in a day: watch it, a restart frees it.",
    hintCrash: n => n + " crash report(s) in 24 h: the files are in the Crashes folder of the realm.",
    hintStale: "The bots' live status file is not written: the map and the live figures stay empty.",
    mkAuctions: "Auctions", mkValue: "Buyout value", mkBuyout: "With a buyout", mkBids: "With bids", mkSoon: "Ending within 1 h",
    mkBot: "Auction house bot", mkHouses: "By auction house", mkSellers: "By seller", mkQualities: "By quality",
    mkClasses: "By kind of item", mkTop: "The most expensive", mkHistory: "Auctions over the week", mkEmpty: "No auction right now.",
    mkHouse: { alliance: "Alliance", horde: "Horde", neutral: "Neutral" },
    mkSeller: { ahbot: "Auction house bot", bots: "Random bots", players: "Players", gone: "Deleted characters" },
    mkQuality: ["Poor", "Common", "Uncommon", "Rare", "Epic", "Legendary", "Artifact", "Heirloom"],
    mkClass: ["Consumable", "Container", "Weapon", "Gem", "Armor", "Reagent", "Projectile", "Trade goods", "Generic",
      "Recipe", "Money", "Quiver", "Quest", "Key", "Permanent", "Miscellaneous", "Glyph"],
    mkItem: "Item", mkCount: "Qty", mkPrice: "Buyout", mkBid: "Bid", mkLeft: "Left", mkFrom: "Seller",
    mkSide: "Side", ilvlWord: "ilvl", minWord: " min", hourWord: " h",
    mkBotActions: "Auction house bot", mkBotHelp: "A sale cycle now, its settings read again, or every auction of the bot taken down.",
    mkUpdate: "Run a cycle", mkReload: "Reload settings", mkEmptyAh: "Empty its auctions",
    mkEmptyConfirm: "Take down every auction of the auction house bot on this realm?",
    gmConsole: "World console", gmOn: p => "connected" + (p ? " · port " + p : ""), gmOffline: "the realm is not running: actions need it online",
    gmNotReady: "not answering yet", gmNotReadyWhy: "The world console does not answer yet: after a start, it waits for the bots to log in (about 5 minutes). Every action below goes through it, so they wait too. Checked again every minute.",
    gmMessage: "Message to every player", gmAnnounce: "Announce in chat", gmNotify: "Notify on screen", gmSave: "Save every character",
    gmMessageHelp: "Sent as the server, to everyone online on this realm.",
    gmPlayers: "Players", gmPlayersHelp: "Characters of real accounts on this realm (bots and the auction house bot left out), online first.",
    gmFilter: "Filter by name or account", gmNone: "No player character on this realm yet.",
    gmName: "Character", gmLevel: "Level", gmAccount: "Account", gmLastSeen: "Last seen", gmNow: "online",
    gmPick: "Pick a player in the list to act on them.", gmActions: "Actions on ",
    gmKick: "Kick", gmRevive: "Revive", gmUnstuck: "Unstuck", gmInn: "to the inn", gmGraveyard: "to the graveyard", gmStart: "to the start zone",
    gmMute: "Mute", gmUnmute: "Unmute", gmMinutes: "minutes", gmReason: "reason", gmSetLevel: "Set level",
    gmGold: "Send gold", gmItem: "Send by mail", gmItemId: "item name or number", gmCount: "count", gmFind: "Find", gmFindNone: "No item of that name.",
    gmMail: "Mail: ", gmMailEmpty: "nothing yet: find an item, then add it (12 at most)", gmAdd: "Add", gmDrop: "Remove",
    gmTeleport: "Teleport", gmPlace: "place (.tele list)", gmPlaceBad: "Pick a place in the list.",
    gmBan: "Ban the account", gmDuration: "30m, 12h, 7d, -1 = for ever", gmUnban: "Unban", gmGmLevel: "GM level",
    gmNewAccount: "New account", gmNewHelp: "For a player of this server. The password stays in this page: only its proof is sent.", gmNewName: "Name: 3 to 16 letters or digits",
    gmNewPassword: "Password: 8 to 16 letters or digits", gmCreate: "Create the account", gmNewBad: "Write a name of 3 to 16 letters or digits, and a password of 8 to 16 letters or digits, different from the name.",
    gmGmLevels: ["Player", "Moderator", "Game master", "Administrator"],
    gmJournal: "Journal", gmJournalEmpty: "No action yet on this realm.", gmDone: "Done", gmFailed: "Refused",
    gmSaveConfirm: "On a large realm, this save can freeze the world for several tens of seconds. Continue?",
    gmSaveSent: "Sent, but the world has not answered yet: the save may still be running, do not click again.",
    gmConfirm: (what, who) => what + " — " + who + "?", gmBanned: "banned", gmMuted: "muted", gmSent: "Sent: ",
    /* private:start */gmOffTools: "The GM tools are turned off in dashboard.json (gmTools).",/* private:end */
    gmReports: "Reports from the game", gmReportsHelp: "Bug reports, suggestions and ticket surveys players sent. Close one once it is dealt with: only this dashboard marks it, the game and its relay keep it.",
    gmNoReport: "Nothing sent from the game yet.", gmRepWindow: "Bug-report window", gmRepBugs: "Bugs and suggestions", gmRepSurveys: "Ticket surveys",
    gmRepState: { created: "sent", queued: "waiting to be sent", posting: "being sent", failed: "not sent", blocked: "refused by the service", uncertain: "to check" },
    gmRepIssue: n => "issue #" + n, gmRepOpen: "open", gmRepClosed: "closed", gmRepClose: "Close", gmRepReopen: "Reopen",
    gmRepClosedBy: (by, at) => "closed" + (by ? " by " + by : "") + (at ? ", " + at : ""), gmRepClosedList: n => n + " closed", gmRepAnswer: (q, a) => "question " + q + ": " + a, gmRepUnreadable: "could not be read",
    gmTickets: "Tickets", gmTicketsHelp: "Players' requests from the game's help window.", gmNoTicket: "No open ticket.",
    gmAnswer: "Answer to the player", gmSendAnswer: "Answer", gmCloseTicket: "Close", gmNote: "Note between game masters",
    gmSaveNote: "Add the note", gmAnswered: "answered", gmWaiting: n => n + (n > 1 ? " tickets" : " ticket") + " not answered yet", gmNewReports: n => n + (n > 1 ? " new reports" : " new report") + " since you last looked", gmIsNote: "note",
    gmWorld: "Restart or stop the world", gmWorldHelp: "Every player is warned in the game until the end. You can cancel during the countdown.",
    gmAdminConfirm: name => "Create " + name + " as an ADMINISTRATOR? It will have every right on this server, yours included.",
    gmPlan: "Planned restart", gmPlanOff: "None planned.", gmPlanNext: "next", gmPlanOn: "On", gmPlanAt: "at", gmPlanWarn: "warned", gmPlanSave: "Save",
    gmDays: ["Mon", "Tue", "Wed", "Thu", "Fri", "Sat", "Sun"], gmPlanEvery: (days, at, warn) => days + " at " + at + ", players warned " + warn + " before",
    gmRestart: "Restart", gmStop: "Stop", gmCancelStop: "Cancel", gmIn: "In", gmDelay: m => (m ? m + " min" : "10 seconds"),
    gmWorldNo: "Available while this realm runs.", gmStarts: { dashboard: "After a restart, this dashboard starts the world again.",
      other: "After a restart, the launcher or the server's own service starts the world again, not this dashboard.",
      nobody: "On this server, nothing starts the world again: after a restart too, you have to start it yourself." },
    gmCounting: { restart: "Restart in", stop: "Stop in" }, gmStopping: "The world is stopping…", gmStarting: "The world is starting again…",
  },
  fr: {
    srvTick: "Tick serveur", srvTickFoot: "moyenne des dernières mises à jour", srvPlayers: "Joueurs en ligne",
    srvBots: "Bots en ligne", srvRam: "Mémoire", srvRamFoot: m => "pic du jour " + m, srvCpu: "Processeur",
    srvCpuFoot: (core, machine) => core + " d'un cœur · " + machine + " du PC", srvCrashes: "Plantages, 24 h",
    srvCrashesFoot: last => (last ? "dernier " + last : "aucun"), srvUptime: "En ligne depuis", srvVersion: v => (v.bots ? "CoA Bots " + v.bots : "repack du " + v.repack) + (v.core ? ", cœur " + v.core : "") + (v.built ? ", compilé le " + v.built : ""), srvStopped: "Ce royaume est arrêté.",
    srvStarting: "Le royaume démarre : le monde ouvre dans un instant.",
    srvConsoleOff: "La console du monde ne répond pas : tick et joueurs inconnus. ",
    srvHealth: "Santé", srvCharts: "Dans le temps", srvDay: "24 heures", srvWeek: "7 jours", srvEvents: "Événements",
    srvNoEvents: "Rien pour l'instant : démarrages, arrêts et rapports de plantage s'affichent ici.", srvEventKinds: { start: "Démarré", stop: "Arrêté", crash: "Rapport de plantage", down: "Tombé tout seul (plantage)", gone: "Arrêté, pas depuis cette page (launcher, console, ou plantage sans rapport)" },
    srvChartTick: "Tick (ms)", srvChartBots: "Bots en ligne", srvChartPlayers: "Joueurs en ligne", srvChartRam: "Mémoire (Mo)", srvChartCpu: "Processeur (% d'un cœur)",
    srvWaiting: "Les premiers points arrivent dans la minute ; les courbes se remplissent pendant que le royaume tourne.",
    srvSampling: s => "mesuré toutes les " + s + " s, sans interroger la base",
    /* private:start */srvOff: "La mesure est coupée (monitorEvery = 0 dans dashboard.json) : seul l'état du moment s'affiche.",/* private:end */
    hintGood: "Tout va bien : le monde se met à jour sans à-coups.",
    hintTick: t => "Le monde met " + t + " ms par mise à jour : le jeu rame au-delà de 150 ms. Moins de bots (Réglages) ou un royaume arrêté aide.",
    hintTickWarn: t => "Le tick est de " + t + " ms : jouable, mais le serveur est chargé.",
    hintRam: (gb, gain) => "La mémoire est passée de " + gb + " à +" + gain + " en un jour : à surveiller, un redémarrage la libère.",
    hintCrash: n => n + " rapport(s) de plantage en 24 h : les fichiers sont dans le dossier Crashes du royaume.",
    hintStale: "Le fichier d'état des bots n'est pas écrit : la carte et les chiffres en direct restent vides.",
    mkAuctions: "Enchères", mkValue: "Valeur en achat immédiat", mkBuyout: "Avec achat immédiat", mkBids: "Avec offres", mkSoon: "Finissent dans l'heure",
    mkBot: "Bot de l'hôtel des ventes", mkHouses: "Par hôtel des ventes", mkSellers: "Par vendeur", mkQualities: "Par qualité",
    mkClasses: "Par type d'objet", mkTop: "Les plus chères", mkHistory: "Enchères sur la semaine", mkEmpty: "Aucune enchère en ce moment.",
    mkHouse: { alliance: "Alliance", horde: "Horde", neutral: "Neutre" },
    mkSeller: { ahbot: "Bot de l'HdV", bots: "Bots aléatoires", players: "Joueurs", gone: "Personnages supprimés" },
    mkQuality: ["Médiocre", "Commun", "Inhabituel", "Rare", "Épique", "Légendaire", "Artefact", "Héritage"],
    mkClass: ["Consommable", "Sac", "Arme", "Gemme", "Armure", "Composant", "Projectile", "Artisanat", "Générique",
      "Recette", "Monnaie", "Carquois", "Quête", "Clé", "Permanent", "Divers", "Glyphe"],
    mkItem: "Objet", mkCount: "Qté", mkPrice: "Achat immédiat", mkBid: "Offre", mkLeft: "Reste", mkFrom: "Vendeur",
    mkSide: "HdV", ilvlWord: "ilvl", minWord: " min", hourWord: " h",
    mkBotActions: "Bot de l'hôtel des ventes", mkBotHelp: "Un cycle de ventes tout de suite, ses réglages relus, ou toutes les enchères du bot retirées.",
    mkUpdate: "Lancer un cycle", mkReload: "Relire les réglages", mkEmptyAh: "Vider ses enchères",
    mkEmptyConfirm: "Retirer toutes les enchères du bot de l'hôtel des ventes sur ce royaume ?",
    gmConsole: "Console du monde", gmOn: p => "connectée" + (p ? " · port " + p : ""), gmOffline: "le royaume est arrêté : les actions demandent qu'il tourne",
    gmNotReady: "ne répond pas encore", gmNotReadyWhy: "La console du monde ne répond pas encore : après un démarrage, elle attend que les bots se connectent (environ 5 minutes). Toutes les actions ci-dessous passent par elle et attendent aussi. Nouvel essai chaque minute.",
    gmMessage: "Message à tous les joueurs", gmAnnounce: "Annonce dans le chat", gmNotify: "Notification à l'écran", gmSave: "Sauvegarder tous les personnages",
    gmMessageHelp: "Envoyé au nom du serveur, à tous les joueurs en ligne sur ce royaume.",
    gmPlayers: "Joueurs", gmPlayersHelp: "Personnages des vrais comptes de ce royaume (bots et bot de l'HdV exclus), en ligne d'abord.",
    gmFilter: "Filtrer par nom ou compte", gmNone: "Aucun personnage joueur sur ce royaume pour l'instant.",
    gmName: "Personnage", gmLevel: "Niveau", gmAccount: "Compte", gmLastSeen: "Vu", gmNow: "en ligne",
    gmPick: "Choisissez un joueur dans la liste pour agir sur lui.", gmActions: "Actions sur ",
    gmKick: "Expulser", gmRevive: "Ressusciter", gmUnstuck: "Débloquer", gmInn: "à l'auberge", gmGraveyard: "au cimetière", gmStart: "en zone de départ",
    gmMute: "Rendre muet", gmUnmute: "Rendre la parole", gmMinutes: "minutes", gmReason: "raison", gmSetLevel: "Fixer le niveau",
    gmGold: "Envoyer de l'or", gmItem: "Envoyer par courrier", gmItemId: "nom ou numéro d'objet", gmCount: "nombre", gmFind: "Chercher", gmFindNone: "Aucun objet de ce nom.",
    gmMail: "Courrier : ", gmMailEmpty: "rien pour l'instant : cherche un objet, puis ajoute-le (12 au plus)", gmAdd: "Ajouter", gmDrop: "Retirer",
    gmTeleport: "Téléporter", gmPlace: "lieu (liste .tele)", gmPlaceBad: "Choisis un lieu dans la liste.",
    gmBan: "Bannir le compte", gmDuration: "30m, 12h, 7d, -1 = définitif", gmUnban: "Débannir", gmGmLevel: "Niveau MJ",
    gmNewAccount: "Nouveau compte", gmNewHelp: "Pour un joueur de ce serveur. Le mot de passe reste dans cette page : seule sa preuve est envoyée.", gmNewName: "Nom : 3 à 16 lettres ou chiffres",
    gmNewPassword: "Mot de passe : 8 à 16 lettres ou chiffres", gmCreate: "Créer le compte", gmNewBad: "Écris un nom de 3 à 16 lettres ou chiffres, et un mot de passe de 8 à 16 lettres ou chiffres, différent du nom.",
    gmGmLevels: ["Joueur", "Modérateur", "Maître de jeu", "Administrateur"],
    gmJournal: "Journal", gmJournalEmpty: "Aucune action sur ce royaume pour l'instant.", gmDone: "Fait", gmFailed: "Refusé",
    gmSaveConfirm: "Sur un gros royaume, cette sauvegarde peut figer le monde plusieurs dizaines de secondes. Continuer ?",
    gmSaveSent: "Commande envoyée, le monde n'a pas encore répondu : la sauvegarde peut être en cours, ne recliquez pas.",
    gmConfirm: (what, who) => what + " — " + who + " ?", gmBanned: "banni", gmMuted: "muet", gmSent: "Envoyé : ",
    /* private:start */gmOffTools: "Les outils MJ sont coupés dans dashboard.json (gmTools).",/* private:end */
    gmReports: "Rapports du jeu", gmReportsHelp: "Rapports de bug, suggestions et avis sur les tickets envoyés par les joueurs. Clos-en un une fois traité : seul ce dashboard le marque, le jeu et son relais le gardent.",
    gmNoReport: "Rien n'a encore été envoyé depuis le jeu.", gmRepWindow: "Fenêtre de rapport de bug", gmRepBugs: "Bugs et suggestions", gmRepSurveys: "Avis sur les tickets",
    gmRepState: { created: "envoyé", queued: "en attente d'envoi", posting: "en cours d'envoi", failed: "non envoyé", blocked: "refusé par le service", uncertain: "à vérifier" },
    gmRepIssue: n => "ticket GitHub n°" + n, gmRepOpen: "ouvert", gmRepClosed: "fermé", gmRepClose: "Clore", gmRepReopen: "Rouvrir",
    gmRepClosedBy: (by, at) => "clos" + (by ? " par " + by : "") + (at ? ", " + at : ""), gmRepClosedList: n => n + (n > 1 ? " clos" : " clos"), gmRepAnswer: (q, a) => "question " + q + " : " + a, gmRepUnreadable: "illisible",
    gmTickets: "Tickets", gmTicketsHelp: "Les demandes des joueurs, envoyées par la fenêtre d'aide du jeu.", gmNoTicket: "Aucun ticket ouvert.",
    gmAnswer: "Réponse au joueur", gmSendAnswer: "Répondre", gmCloseTicket: "Fermer", gmNote: "Note entre maîtres de jeu",
    gmSaveNote: "Ajouter la note", gmAnswered: "répondu", gmWaiting: n => n + (n > 1 ? " tickets sans réponse" : " ticket sans réponse"), gmNewReports: n => n + (n > 1 ? " nouveaux rapports" : " nouveau rapport") + " depuis ta dernière visite", gmIsNote: "note",
    gmWorld: "Redémarrer ou arrêter le monde", gmWorldHelp: "Les joueurs sont prévenus en jeu jusqu'à la fin. On peut annuler pendant le compte à rebours.",
    gmAdminConfirm: name => "Créer " + name + " comme ADMINISTRATEUR ? Il aura tous les droits sur ce serveur, les tiens compris.",
    gmPlan: "Redémarrage planifié", gmPlanOff: "Aucun de planifié.", gmPlanNext: "prochain", gmPlanOn: "Actif", gmPlanAt: "à", gmPlanWarn: "prévenus", gmPlanSave: "Enregistrer",
    gmDays: ["lun", "mar", "mer", "jeu", "ven", "sam", "dim"], gmPlanEvery: (days, at, warn) => days + " à " + at + ", joueurs prévenus " + warn + " avant",
    gmRestart: "Redémarrer", gmStop: "Arrêter", gmCancelStop: "Annuler", gmIn: "Dans", gmDelay: m => (m ? m + " min" : "10 secondes"),
    gmWorldNo: "Disponible quand ce royaume tourne.", gmStarts: { dashboard: "Après un redémarrage, ce dashboard relance le monde.",
      other: "Après un redémarrage, c'est le launcher ou le service du serveur qui relance le monde, pas ce dashboard.",
      nobody: "Sur ce serveur, rien ne relance le monde : même après un redémarrage, il faut le relancer soi-même." },
    gmCounting: { restart: "Redémarrage dans", stop: "Arrêt dans" }, gmStopping: "Le monde s'arrête…", gmStarting: "Le monde redémarre…",
  },
  zh: {
    srvTick: "服务器帧耗时", srvTickFoot: "最近若干次更新的平均值", srvPlayers: "在线玩家",
    srvBots: "在线机器人", srvRam: "内存占用", srvRamFoot: m => "今日峰值 " + m, srvCpu: "处理器",
    srvCpuFoot: (core, machine) => "单核的 " + core + " · 整机的 " + machine, srvCrashes: "最近 24 小时崩溃",
    srvCrashesFoot: last => (last ? "最近一次 " + last : "无"), srvUptime: "已运行", srvVersion: v => (v.bots ? "CoA 机器人 " + v.bots : "整合包 " + v.repack) + (v.core ? "，核心 " + v.core : "") + (v.built ? "，编译于 " + v.built : ""), srvStopped: "本国度的 世界服务器 未在运行。",
    srvStarting: "世界服务器 正在启动：世界即将开放。",
    srvConsoleOff: "世界控制台无响应：帧耗时与在线人数未知。",
    srvHealth: "运行状态", srvCharts: "历史曲线", srvDay: "24 小时", srvWeek: "7 天", srvEvents: "事件记录",
    srvNoEvents: "暂无记录：启动、停止与崩溃报告会显示在这里。", srvEventKinds: { start: "已启动", stop: "已停止", crash: "崩溃报告", down: "自行掉线（崩溃）" },
    srvChartTick: "帧耗时（毫秒）", srvChartBots: "在线机器人", srvChartPlayers: "在线玩家", srvChartRam: "内存（MB）", srvChartCpu: "处理器（单核百分比）",
    srvWaiting: "第一组数据约一分钟后出现，随着国度运行曲线会逐步充实。",
    srvSampling: s => "每 " + s + " 秒采样一次，不查询数据库",
    srvOff: "采样已关闭（面板配置文件 中 采样间隔设置 = 0）：只显示当前状态。",
    hintGood: "一切正常：世界更新流畅。",
    hintTick: t => "世界每次更新耗时 " + t + " 毫秒：超过 150 毫秒操作会明显迟滞。可减少机器人（机器人设置）或停掉一个国度。",
    hintTickWarn: t => "帧耗时为 " + t + " 毫秒：可以游玩，但服务器负载偏高。",
    hintRam: (gb, gain) => "内存从 " + gb + " 在一天内上涨了 " + gain + "：请留意，重启可释放。",
    hintCrash: n => "最近 24 小时有 " + n + " 份崩溃报告：文件位于该国度的 Crashes 目录。",
    hintStale: "机器人的实时状态文件没有写入：地图与实时数据将保持空白。",
    mkAuctions: "拍卖总数", mkValue: "一口价总额", mkBuyout: "有一口价", mkBids: "有竞价", mkSoon: "1 小时内结束",
    mkBot: "拍卖行机器人", mkHouses: "按拍卖行", mkSellers: "按卖家", mkQualities: "按品质",
    mkClasses: "按物品类型", mkTop: "最贵拍品", mkHistory: "一周拍卖走势", mkEmpty: "当前没有拍卖。",
    mkHouse: { alliance: "联盟", horde: "部落", neutral: "中立" },
    mkSeller: { ahbot: "拍卖行机器人", bots: "随机机器人", players: "玩家", gone: "已删除角色" },
    mkQuality: ["粗糙", "普通", "优秀", "精良", "史诗", "传说", "神器", "传家宝"],
    mkClass: ["消耗品", "容器", "武器", "宝石", "护甲", "施法材料", "弹药", "商品", "杂项",
      "配方", "货币", "箭袋", "任务物品", "钥匙", "永久物品", "其它", "雕文"],
    mkItem: "物品", mkCount: "数量", mkPrice: "一口价", mkBid: "竞价", mkLeft: "剩余", mkFrom: "卖家",
    mkSide: "阵营", ilvlWord: "装等", minWord: " 分钟", hourWord: " 小时",
    mkBotActions: "拍卖行机器人", mkBotHelp: "立即执行一次售货周期、重新读取 拍卖行配置文件 设置，或撤下该机器人的全部拍卖。",
    mkUpdate: "执行一次周期", mkReload: "重载设置", mkEmptyAh: "清空其拍卖",
    mkEmptyConfirm: "撤下本国度拍卖行机器人的全部拍卖？",
    gmConsole: "世界控制台", gmOn: p => "已连接 · 端口 " + p, gmOffline: "国度未运行：操作需要它在线",
    gmMessage: "全服公告", gmAnnounce: "在聊天频道公告", gmNotify: "在屏幕提示", gmSave: "保存所有角色",
    gmMessageHelp: "以服务器身份发送给本国度所有在线玩家。",
    gmPlayers: "玩家列表", gmPlayersHelp: "本国度真实账号的角色（不含机器人与拍卖行机器人），在线者优先。",
    gmFilter: "按角色名或账号筛选", gmNone: "本国度暂无玩家角色。",
    gmName: "角色", gmLevel: "等级", gmAccount: "账号", gmLastSeen: "最后在线", gmNow: "在线",
    gmPick: "在列表中选择一名玩家进行操作。", gmActions: "操作对象：",
    gmKick: "踢下线", gmRevive: "复活", gmUnstuck: "脱离卡死", gmInn: "送回旅店", gmGraveyard: "送回墓地", gmStart: "送回出生地",
    gmMute: "禁言", gmUnmute: "解除禁言", gmMinutes: "分钟", gmReason: "理由", gmSetLevel: "设置等级",
    gmGold: "邮寄金币", gmItem: "邮寄物品", gmItemId: "物品编号", gmCount: "数量",
    //By leewheel 2026年12月14日 补齐上游 3.4.9「多物品邮寄/传送」新增词条的中文
    gmFind: "查找", gmFindNone: "找不到该名称的物品。",
    gmMail: "邮件：", gmMailEmpty: "还没有物品：先查找，再添加（最多 12 件）", gmAdd: "添加", gmDrop: "移除",
    gmTeleport: "传送", gmPlace: "地点（.tele 列表）", gmPlaceBad: "请从列表中选择一个地点。",
    //End By leewheel
    gmBan: "封禁账号", gmDuration: "30m、12h、7d，-1 表示永久", gmUnban: "解除封禁", gmGmLevel: "GM 等级",
    gmGmLevels: ["普通玩家", "监督者", "游戏管理员", "管理员"],
    gmJournal: "操作日志", gmJournalEmpty: "本国度暂无操作记录。", gmDone: "已完成", gmFailed: "已拒绝",
    gmConfirm: (what, who) => what + " —— " + who + "？", gmBanned: "已封禁", gmMuted: "已禁言", gmSent: "已发送：",
    //By leewheel 20261230 补齐上游 3.7 新增中文词条：保存全服数据的确认与大服卡顿提示
    gmSaveConfirm: "在人数多的国度，保存全服数据可能会让世界卡住几十秒。要继续吗？",
    gmSaveSent: "已发送，但世界服务器还没有回应：保存可能仍在进行，请不要重复点击。",
    gmOffTools: "GM 工具已在 面板配置文件 中关闭（GM工具开关）。",
  
    gmAdminConfirm: name => "确定把 " + name + " 创建为管理员吗？它将拥有本服的全部权限，包括你的权限。",
    gmAnswer: "回复玩家",
    gmCounting: { restart: "重启倒计时", stop: "停服倒计时" },
    gmDays: ["周一", "周二", "周三", "周四", "周五", "周六", "周日"],
    gmNewAccount: "新建账号",
    gmNewPassword: "密码：8 到 16 位字母或数字",
    gmNoReport: "游戏里还没有提交任何报告。",
    gmNotReady: "尚未响应",
    gmPlan: "计划重启",
    gmRepIssue: n => "问题 #" + n,
    gmRepState: { created: "已提交", queued: "等待发送", posting: "正在发送", failed: "发送失败", blocked: "被服务拒绝", uncertain: "待核实" },
    gmReports: "来自游戏的报告",
    gmRestart: "重启",
    gmSaveNote: "添加备注",
    gmTickets: "工单",
    gmWorld: "重启或停止世界服务器",
    gmWorldNo: "本国度运行时可用。",
    //By leewheel 20261206 上游合并后新增的 GM 建号/举报/工单/定时重启词条，全部补中文，避免 GM 面板回退英文
    gmNotReadyWhy: "世界控制台还没有响应：服务器启动后它要等机器人登录（大约 5 分钟）。下面所有操作都要经过它，所以也会一起等待。每分钟会自动重试。",
    gmNewHelp: "给本服务器的玩家建号。密码只留在这个页面里：只会发送密码的验证值。",
    gmNewName: "账号：3 到 16 位字母或数字",
    gmCreate: "创建账号",
    gmNewBad: "请填写 3 到 16 位字母或数字的账号，以及 8 到 16 位字母或数字的密码，且密码不能与账号相同。",
    gmReportsHelp: "只读：玩家从游戏里提交的 BUG 报告、建议与工单评价。",
    gmRepWindow: "BUG 报告窗口",
    gmRepBugs: "BUG 与建议",
    gmRepSurveys: "工单评价",
    gmRepOpen: "打开中",
    gmRepClosed: "已关闭",
    //By leewheel 20261208 补齐上游新增的举报“关闭/重开/关闭人/已关闭计数”词条，否则 GM 面板回退英文
    gmRepClose: "关闭",
    gmRepReopen: "重新打开",
    gmRepClosedBy: (by, at) => "已关闭" + (by ? "（" + by + "）" : "") + (at ? "，" + at : ""),
    gmRepClosedList: n => "已关闭 " + n + " 条",
    //End By leewheel
    gmRepAnswer: (q, a) => "问题 " + q + "：" + a,
    gmRepUnreadable: "读不出来",
    gmTicketsHelp: "玩家从游戏帮助窗口提交的请求。",
    gmNoTicket: "没有未处理的工单。",
    gmSendAnswer: "回复",
    gmCloseTicket: "关闭工单",
    gmNote: "GM 内部备注",
    gmAnswered: "已回复",
    gmWaiting: n => "还有 " + n + " 张工单未回复",
    gmNewReports: n => "上次查看后有 " + n + " 条新报告",
    gmIsNote: "备注",
    gmWorldHelp: "倒计时结束前会一直提醒游戏内所有玩家。倒计时期间可以取消。",
    gmPlanOff: "没有安排。",
    gmPlanNext: "下次",
    gmPlanOn: "开启",
    gmPlanAt: "于",
    gmPlanWarn: "提前提醒",
    gmPlanSave: "保存",
    gmPlanEvery: (days, at, warn) => days + " 的 " + at + "，提前 " + warn + " 提醒玩家",
    gmStop: "停止",
    gmCancelStop: "取消",
    gmIn: "还有",
    gmDelay: m => (m ? m + " 分钟" : "10 秒"),
    gmStarts: { dashboard: "重启后由这个仪表盘重新启动世界。",
      other: "重启后由启动器或服务器自带的服务重新启动世界，不是这个仪表盘。",
      nobody: "这台服务器上没有任何东西会自动重启世界：重启之后也要你自己启动。" },
    gmStopping: "世界服务器正在停止……",
    gmStarting: "世界服务器正在重新启动……",
    //End By leewheel
  },
};
// The shared page names no setting; a signed-in administrator is given the full sentences (TIPS, vivant.js).
const SERVER_VISITOR_WORDS = {
  en: { srvOff: "Measuring is off: only the state of the moment is shown.", gmOffTools: "The GM tools are turned off." },
  fr: { srvOff: "La mesure est coupée : seul l'état du moment s'affiche.", gmOffTools: "Les outils MJ sont coupés." },
  //By leewheel 20261230 补齐中文词表：访客页的服务器提示（公开页面不带配置项名）
  zh: { srvOff: "统计已关闭：只显示当前状态。", gmOffTools: "GM 工具已关闭。" },
};
const SW = () => {
  const words = SERVER_WORDS[lang] || SERVER_WORDS.en, tips = typeof TIPS === "object" && TIPS;
  return PUBLIC ? { ...words, ...(SERVER_VISITOR_WORDS[lang] || SERVER_VISITOR_WORDS.en), ...(tips ? tips.server[lang] || tips.server.en : {}) } : words;
};
const gb = gigabytes;
const ago = ts => {
  const minutes = Math.max(0, Math.round((Date.now() / 1000 - ts) / 60));
  //By leewheel 20261206 分钟/小时单位也按语言取：中文页面以前显示「7 h」
  const words = SW();
  if (minutes < 60) return minutes + words.minWord;
  if (minutes < 48 * 60) return Math.round(minutes / 60) + words.hourWord;
  //End By leewheel
  return Math.round(minutes / 1440) + (lang === "fr" ? " j" : (lang === "zh" ? " 天" : " d"));
};
const coins = copper => {
  const g = Math.floor(copper / 10000), s = Math.floor(copper / 100) % 100, c = copper % 100;
  return (g ? '<span class="coin g">' + num(g) + "</span>" : "") + (s || g ? '<span class="coin s">' + s + "</span>" : "") +
    (!g && (c || !s) ? '<span class="coin c">' + c + "</span>" : "");   // 30 silver, not "30 s 0 c"
};
const QUALITY_COLORS = ["#9d9d9d", "#eee2c6", "#1eff00", "#3b8cff", "#b36df2", "#ff8a1e", "#e6cc80", "#00ccff"];
//By leewheel 20261206 种族名按语言取：谁在线页以前写死英文，中文界面也会显示 Human / Undead
const RACES = {
  en: { 1: "Human", 2: "Orc", 3: "Dwarf", 4: "Night Elf", 5: "Undead", 6: "Tauren", 7: "Gnome", 8: "Troll",
        10: "Blood Elf", 11: "Draenei" },
  fr: { 1: "Humain", 2: "Orc", 3: "Nain", 4: "Elfe de la nuit", 5: "Mort-vivant", 6: "Tauren", 7: "Gnome",
        8: "Troll", 10: "Elfe de sang", 11: "Draeneï" },
  zh: { 1: "人类", 2: "兽人", 3: "矮人", 4: "暗夜精灵", 5: "亡灵", 6: "牛头人", 7: "侏儒", 8: "巨魔",
        10: "血精灵", 11: "德莱尼" },
};
const raceName = (id) => (RACES[lang] || RACES.zh)[id] || "";
//End By leewheel

async function getJson(url) {
  const answer = await fetch(url, { cache: "no-store" });
  const data = await answer.json();
  if (!answer.ok && !data.error) data.error = "HTTP " + answer.status;
  return data;
}

/* ------------------------------------------------------------- the server's messages, in French ---- */
// The dashboard's server answers in English; shown through serverSays() (dashboard.js). %s stands for a name, a number or
// a detail, kept in its order. What the game server, the database or Windows says itself is not here: it stays as it is.
const SAYS_FR = {
  // the page and the dashboard
  "TypeError: Failed to fetch": "Le dashboard ne répond pas.",
  "TypeError: NetworkError when attempting to fetch resource.": "Le dashboard ne répond pas.",
  "The dashboard is busy. Try again in a moment.": "Le dashboard est occupé. Réessaie dans un instant.",
  "The server did not answer.": "Le serveur n’a pas répondu.",
  "unknown host": "adresse inconnue",
  "writes are allowed from this machine only": "les modifications ne sont acceptées que depuis cette machine",
  "writes are allowed from this dashboard's own page only": "les modifications ne sont acceptées que depuis la page de ce dashboard",
  "This is accepted from the dashboard's own page only.": "Accepté seulement depuis la page de ce dashboard.",
  "expected Content-Type: application/json": "la demande n’est pas au format JSON",
  "expected a JSON object": "la demande n’est pas dans la forme attendue",
  "expected a JSON object of settings": "les réglages ne sont pas dans la forme attendue",
  "too long": "trop long", "not an object": "forme inattendue",
  "Unknown realm.": "Royaume inconnu.", "unknown action": "action inconnue", "Unknown action.": "Action inconnue.",
  "status file unreadable: %s": "fichier d’état illisible : %s",
  "status file is %s s old; is the server running?": "le fichier d’état a %s s ; le serveur tourne-t-il ?",
  "The log folder cannot be read.": "Le dossier des journaux est illisible.",
  // the database
  "The game database did not answer: %s": "La base du jeu n’a pas répondu : %s",
  "%s is not a database name": "%s n’est pas un nom de base",
  // the maps taken from the client
  "Give the game client folder.": "Indique le dossier du client du jeu.",
  "Already running.": "Déjà en cours.", "could not start the tool: %s": "l’outil n’a pas démarré : %s",
  // the settings
  "unknown setting": "réglage inconnu", "value is empty": "valeur vide", "value may not span lines": "une seule ligne",
  "expected 0 or 1": "0 ou 1 attendu", "expected a whole number": "nombre entier attendu", "expected a number": "nombre attendu",
  "expected numbers separated by commas": "nombres séparés par des virgules attendus", "value is too long": "valeur trop longue",
  "a name without quotes, at most 100 characters": "un nom sans guillemets, 100 caractères au plus",
  "expected one of %s": "une de ces valeurs attendue : %s", "file not found: %s": "fichier introuvable : %s",
  "setting not found in %s": "réglage introuvable dans %s", "%s not found next to %s": "%s introuvable à côté de %s",
  // CoA Mind
  "one line, without quotes": "une seule ligne, sans guillemets", "not one of the choices": "pas dans la liste des choix",
  "not a model name": "ce n’est pas un nom de modèle", "https is not supported by CoA Mind: use http://": "CoA Mind n’accepte pas https : utilise http://",
  "no user or password in the address": "ni utilisateur ni mot de passe dans l’adresse",
  "expected http://host or http://host:port, without a path": "http://hôte ou http://hôte:port attendu, sans chemin",
  "the port must be between 1 and 65535": "le port va de 1 à 65535",
  "no answer from Ollama at this address (%s)": "Ollama ne répond pas à cette adresse (%s)",
  "this server does not have this setting yet (CoA Bots 3.4.2)": "ce serveur n’a pas encore ce réglage (CoA Bots 3.4.2)",
  "a character's name is letters only": "un nom de personnage n’a que des lettres",
  // the roleplay cards and the legends, where their own page has no shorter words
  "Pick a mood or write a few words.": "Choisis une humeur ou écris quelques mots.", "Unknown mood.": "Humeur inconnue.",
  "A name is needed.": "Il faut un nom.", "A few sentences are needed.": "Il faut quelques phrases.",
  "At most %s characters.": "%s caractères au plus.", "At most %s characters each.": "%s caractères au plus chacun.", "At most %s aliases.": "%s alias au plus.",
  // the armory
  "The armory could not start: %s": "L’armurerie n’a pas démarré : %s", "No character by that name.": "Aucun personnage de ce nom.",
  "Type at least two letters of a character name.": "Tape au moins deux lettres d’un nom de personnage.",
  "A character name is letters, with one space at most.": "Un nom de personnage n’a que des lettres, avec une espace au plus.",
  // the world console
  "This realm's console port is unknown: start it once from the launcher.": "Le port de la console de ce royaume est inconnu : lance-le une fois depuis le launcher.",
  "The world's console did not take it. Tell an administrator of the server.": "La console du monde n’a pas pris la commande. Préviens un administrateur du serveur.",
  "The world console did not answer in time.": "La console du monde n’a pas répondu à temps.",
  "The world console closed the connection (%s).": "La console du monde a fermé la connexion (%s).",
  "The world console refused the account given by %s.": "La console du monde a refusé le compte donné par %s.",
  "The GM tools are turned off on this server.": "Les outils MJ sont coupés sur ce serveur.",
  // the game master's forms
  "Write the %s.": "Il manque %s.", "The %s is %s characters at most.": "Trop long pour %s : %s caractères au plus.",
  "The %s is a whole number.": "Nombre entier attendu pour %s.", "The %s is between %s and %s.": "Valeur hors limites pour %s : de %s à %s.",
  "Pick a character in the list.": "Choisis un personnage dans la liste.", "Pick a place in the list.": "Choisis un lieu dans la liste.",
  "An account name is letters, digits and _ only.": "Un nom de compte n’a que des lettres, des chiffres et _.",
  "A mail holds 1 to %s items.": "Un courrier contient de 1 à %s objets.", "Each item is a number and a count.": "Chaque objet a un numéro et une quantité.",
  "Unstuck to the inn, the graveyard or the start zone.": "Décoincer vers l’auberge, le cimetière ou la zone de départ.",
  "A duration like 30m, 12h, 7d, 2w, or -1 for ever.": "Une durée comme 30m, 12h, 7d, 2w, ou -1 pour toujours.",
  "The auction house bot can update, reload or empty.": "Le bot de l’hôtel des ventes sait mettre à jour, recharger ou vider.",
  "Write 2 to 60 letters of the item's name, or its number.": "Écris de 2 à 60 lettres du nom de l’objet, ou son numéro.",
  "Unknown kind of report.": "Type de signalement inconnu.", "Unknown report.": "Signalement inconnu.",
  "Closing reports is not set up here.": "Clore les signalements n’est pas prévu ici.",
  // restarts and stops
  "There is no countdown to cancel.": "Aucun compte à rebours à annuler.", "Too late: the world is already stopping.": "Trop tard : le monde s’arrête déjà.",
  "Pick one of the delays in the list.": "Choisis un des délais de la liste.", "A restart or a stop is already under way.": "Un redémarrage ou un arrêt est déjà en cours.",
  "The hour is HH:MM, 00:00 to 23:59.": "L’heure s’écrit HH:MM, de 00:00 à 23:59.", "Pick at least one day.": "Choisis au moins un jour.",
  "Pick a warning in the list.": "Choisis un délai d’annonce dans la liste.", "Planned restarts turned off.": "Redémarrages prévus coupés.",
  "Planned restart: %s at %s, players warned %s before.": "Redémarrage prévu : %s à %s, joueurs prévenus %s avant.",
  "The world is running again.": "Le monde tourne de nouveau.",
  // signing in and accounts
  "Sign in with a game master account.": "Connecte-toi avec un compte de maître de jeu.",
  "Sign-in only works from the local network or a VPN.": "La connexion ne marche que depuis le réseau local ou un VPN.",
  "Wrong account name or password.": "Nom de compte ou mot de passe faux.", "Too many failed tries. Wait 15 minutes.": "Trop d’essais ratés. Attends 15 minutes.",
  "Too many sign-ins at once. Try again in a minute.": "Trop de connexions à la fois. Réessaie dans une minute.",
  "This sign-in took too long. Try again.": "Cette connexion a pris trop de temps. Réessaie.", "Too many open sessions.": "Trop de sessions ouvertes.",
  "The server's console account cannot sign in here.": "Le compte de console du serveur ne peut pas se connecter ici.",
  "This account's password is its own name. Change it in the game first.": "Le mot de passe de ce compte est son propre nom. Change-le d’abord en jeu.",
  "This account is not a game master's.": "Ce compte n’est pas celui d’un maître de jeu.",
  "Your GM level does not allow this.": "Ton niveau de MJ ne le permet pas.",
  "Your GM level does not allow creating an account of this level.": "Ton niveau de MJ ne permet pas de créer un compte de ce niveau.",
  "Unknown player.": "Joueur inconnu.",
  "The server's console, service and bot accounts cannot be changed here.": "Les comptes de console, de service et des bots ne se modifient pas ici.",
  "You cannot do this to an account of your own level or higher.": "Impossible sur un compte de ton niveau ou au-dessus.",
  "An account name is 3 to 16 letters or digits.": "Un nom de compte a de 3 à 16 lettres ou chiffres.", "Pick a level in the list.": "Choisis un niveau dans la liste.",
  "The password did not arrive. Try again.": "Le mot de passe n’est pas arrivé. Réessaie.",
  "The password cannot be the account's name, nor empty.": "Le mot de passe ne peut être ni vide, ni le nom du compte.",
  "Too many new accounts. Try again in an hour.": "Trop de nouveaux comptes. Réessaie dans une heure.", "This account already exists.": "Ce compte existe déjà.",
  "The server did not create it: %s": "Le serveur ne l’a pas créé : %s",
  "The account exists but its password was not set: set it from the server's PC.": "Le compte existe mais son mot de passe n’est pas posé : pose-le depuis le PC du serveur.",
  "The account exists, as a player: the server refused its level. %s": "Le compte existe, comme joueur : le serveur a refusé son niveau. %s",
  "ADMINISTRATOR account %s created: it has every right on this server.": "Compte ADMINISTRATEUR %s créé : il a tous les droits sur ce serveur.",
  "Account %s created: %s.": "Compte %s créé : %s.",

};
const SAYS_NOUNS_FR = { message: "le message", reason: "la raison", subject: "l’objet du courrier", answer: "la réponse", note: "la note", level: "le niveau",
  "GM level": "le niveau de MJ", "duration in minutes": "la durée en minutes", "amount of gold": "la somme d’or", "ticket number": "le numéro du ticket",
  "item number": "le numéro d’objet", count: "la quantité", Mon: "lundi", Tue: "mardi", Wed: "mercredi", Thu: "jeudi", Fri: "vendredi", Sat: "samedi", Sun: "dimanche" };
const SAYS_PATTERNS = [];
function learnSays(table) {
  Object.assign(SAYS_FR, table);
  for (const [en, fr] of Object.entries(table)) if (en.includes("%s"))
    SAYS_PATTERNS.push([new RegExp("^" + en.replace(/[.*+?^${}()|[\]\\]/g, "\\$&").replace(/%s/g, "([^]+?)") + "$"), fr]);
}
learnSays(SAYS_FR);
// Those that name a file or a setting: not in the shared page's script, a signed-in administrator is given them.
/* private:start */learnSays({
  "No Data\\common.MPQ in %s: pick the folder the game itself is installed in.": "Pas de Data\\common.MPQ dans %s : choisis le dossier où le jeu est installé.",
  "worldmap.json has not been generated": "worldmap.json n’a pas encore été créé",
  "this server's worldserver.conf was not found": "le worldserver.conf de ce serveur est introuvable",
  "The database is not answering: is MySQL running? (mysql.exe exit code %s)": "La base de données ne répond pas : MySQL est-il lancé ? (mysql.exe, code %s)",
  "The database is not answering: is MySQL running? (%s)": "La base de données ne répond pas : MySQL est-il lancé ? (%s)",
  "no mysql.exe in %s (set mysqlExe in dashboard.json)": "pas de mysql.exe dans %s (règle mysqlExe dans dashboard.json)",
  "dashboard.json: %s is not a database name": "dashboard.json : %s n’est pas un nom de base",
  "The server's dbc folder was not found; set dbcDir in dashboard.json.": "Le dossier dbc du serveur est introuvable ; règle dbcDir dans dashboard.json.",
  "pvp_build.py: code %s": "pvp_build.py : code %s",
  "The world console is not reachable: is this realm's worldserver running?": "La console du monde est injoignable : le worldserver de ce royaume tourne-t-il ?",
  "The world console refused the repack account (Settings\\repack.json).": "La console du monde a refusé le compte du repack (Settings\\repack.json).",
  "The world console is turned off in dashboard.json (gmTools, console).": "La console du monde est coupée dans dashboard.json (gmTools, console).",
  "The GM tools are turned off in dashboard.json (gmTools).": "Les outils MJ sont coupés dans dashboard.json (gmTools).",
  "The world did not start again: see data/restart.log.": "Le monde n’a pas redémarré : voir data/restart.log.",
  "%s.json unreadable: %s": "%s.json illisible : %s",
  "%s.json: not a JSON object": "%s.json : forme inattendue",
  "%s.json: schema %s is not one this dashboard reads (%s)": "%s.json : format %s inconnu de ce dashboard (%s)",
});/* private:end */
SERVER_SAYS = text => {
  if (Object.hasOwn(SAYS_FR, text)) return SAYS_FR[text];
  for (const [pattern, fr] of SAYS_PATTERNS) {
    const found = pattern.exec(text);
    if (found) { let n = 0; return fr.replace(/%s/g, () => { const part = found[++n]; const known = part.split(",").map(x => SAYS_NOUNS_FR[x]); return known.every(Boolean) ? known.join(", ") : SERVER_SAYS(part); }); }
  }
  // "ValueError: ..." as the server names what went wrong: the sentence alone when it is known.
  const typed = /^(?:\w+(?:Error|Refused|Exception)|Error): ([^]+)$/.exec(text), inner = typed && SERVER_SAYS(typed[1]);
  return inner && inner !== typed[1] ? inner : text;
};

/* ------------------------------------------------------------- server health ---- */
let PERF = null, PERF_SPAN = "day", perfTimer = null;

async function loadPerf() {
  PERF = await getJson("/api/perf?span=" + PERF_SPAN).catch(error => ({ error: String(error) }));
  renderPerf();
}

function perfHints(state, points, crashes) {
  const words = SW(), hints = [];
  const tick = state.tickMean != null ? state.tickMean : state.tick;
  if (tick != null && tick >= 150) hints.push(["bad", words.hintTick(num(tick))]);
  else if (tick != null && tick >= 100) hints.push(["warn", words.hintTickWarn(num(tick))]);
  const rams = points.filter(p => p.ram != null);
  if (PERF_SPAN === "day" && rams.length > 120) {
    const first = rams.slice(0, 30).reduce((a, p) => a + p.ram, 0) / 30, last = rams.slice(-30).reduce((a, p) => a + p.ram, 0) / 30;
    if (last - first > 1024 && last > first * 1.3) hints.push(["warn", words.hintRam(gb(first), gb(last - first))]);
  }
  if (crashes && crashes.crashes24h) hints.push(["bad", words.hintCrash(crashes.crashes24h)]);
  if (state.running && state.bots == null && LIVE && LIVE.missing) hints.push(["warn", words.hintStale]);
  if (state.running && !hints.length) hints.push(["good", words.hintGood]);
  return hints;
}

function renderPerf() {
  const host = document.getElementById("serverPage");
  if (!host || !PERF) return;
  const words = SW();
  if (PERF.error) { host.innerHTML = '<div class="banner">' + esc(serverSays(PERF.error)) + "</div>"; return; }
  const state = PERF.state || {}, points = PERF.points || [], crashes = PERF.crashes || {};
  const tick = state.tickMean != null ? state.tickMean : state.tick;
  const peak = Math.max.apply(null, points.map(p => p.ramMax || p.ram || 0).concat([0]));
  const cpu = state.cpu;
  const tiles = [
    [words.srvTick, tick == null ? "–" : num(tick) + " ms", words.srvTickFoot, tickClass(tick)],
    [words.srvPlayers, state.players == null ? "–" : num(state.players), state.characters != null ? num(state.characters) + (lang === "fr" ? " personnages dans le monde" : (lang === "zh" ? " 个角色在世界里" : " characters in world")) : ""],
    [words.srvBots, state.bots == null ? "–" : num(state.bots), ""],
    [words.srvRam, state.ramMo == null ? "–" : gb(state.ramMo), peak ? words.srvRamFoot(gb(peak)) : ""],
    [words.srvCpu, cpu == null ? "–" : one(cpu / (PERF.cores || 1)) + " %", cpu == null ? "" : words.srvCpuFoot(one(cpu) + " %", one(cpu / (PERF.cores || 1)) + " %")],
    [words.srvCrashes, num(crashes.crashes24h || 0), words.srvCrashesFoot(crashes.lastCrash), crashes.crashes24h ? "bad" : ""],
  ];
  const status = state.running ? "running" : state.starting ? "starting" : state.disabled ? "disabled" : "stopped";
  const banner = !state.running && VIEW !== "control" ?   // Server control says it once, above its actions
    '<div class="banner">' + esc(state.starting ? words.srvStarting : words.srvStopped) + "</div>"
    : state.ra === false ? '<div class="banner">' + esc(words.srvConsoleOff + (state.raError || "")) + "</div>" : "";
  const hints = perfHints(state, points, crashes).map(h => '<li class="hint ' + h[0] + '">' + esc(h[1]) + "</li>").join("");
  const events = (PERF.events || []).slice().reverse().slice(0, 14).map(e =>
    '<li class="event ' + esc(e.kind) + '"><span class="when num">' + esc(when(e.ts)) + "</span>" +
    esc(words.srvEventKinds[e.kind] || e.kind) + (e.text ? ' <span class="meta">' + esc(e.text) + "</span>" : "") + "</li>").join("");
  host.innerHTML = banner +
    '<section class="card server-head mode-' + esc((PERF.realm || {}).mode || REALM) + '"><span class="gem big" aria-hidden="true"></span>' +
      "<div><h2>" + esc((PERF.realm || {}).name || "") + ' <span class="state-badge ' + status + '">' + esc(W.realmState[status]) + "</span></h2>" +
      '<div class="meta">' + (PERF.version ? esc(words.srvVersion(PERF.version)) + " · " : "") + (state.uptime ? esc(words.srvUptime + " " + state.uptime) + " · " : "") +
      (PERF.every ? esc(words.srvSampling(PERF.every)) : esc(words.srvOff)) + (state.pid ? " · pid " + state.pid : "") + "</div></div></section>" +
    '<div class="figures">' + tiles.map(t => '<div class="figure ' + (t[3] || "") + '"><div class="label">' + esc(t[0]) +
      '</div><div class="value num">' + esc(t[1]) + '</div><div class="foot">' + esc(t[2]) + "</div></div>").join("") + "</div>" +
    '<div class="grid wide"><section class="card"><h2>' + esc(words.srvCharts) + ' <span class="sub"></span></h2>' +
      '<div class="tabs" role="tablist" id="perfSpan"><button type="button" data-span="day" aria-selected="' + (PERF_SPAN === "day") + '">' + esc(words.srvDay) +
      '</button><button type="button" data-span="week" aria-selected="' + (PERF_SPAN === "week") + '">' + esc(words.srvWeek) + "</button></div>" +
      '<div class="perf-charts">' + ["tick", "bots", "ram", "cpu"].map(k => '<div><h3 class="chart-title" id="perfTitle-' + k + '"></h3><div class="chart" id="perf-' + k + '"></div></div>').join("") + "</div></section>" +
    '<div><section class="card"><h2>' + esc(words.srvHealth) + '</h2><ul class="hints">' + hints + "</ul></section>" +
      '<section class="card"><h2>' + esc(words.srvEvents) + '</h2><ul class="events">' + (events || '<li class="empty">' + esc(words.srvNoEvents) + "</li>") + "</ul></section></div></div>";
  const charts = [["tick", words.srvChartTick, p => p.tick, "var(--gold)"], ["bots", words.srvChartBots, p => p.bots, "var(--realm)"],
    ["ram", words.srvChartRam, p => p.ram, "var(--accent)"], ["cpu", words.srvChartCpu, p => p.cpu, "var(--horde)"]];
  for (const [key, title, value, color] of charts) {
    document.getElementById("perfTitle-" + key).textContent = title;
    const shown = points.filter(p => value(p) != null).map(p => ({ ts: p.ts, v: value(p) }));
    const target = document.getElementById("perf-" + key);
    if (shown.length < 2) { target.innerHTML = '<p class="empty">' + esc(words.srvWaiting) + "</p>"; continue; }
    lineChart(target, shown, { value: p => p.v, label: title, unit: "", color: color });
  }
}

document.addEventListener("click", event => {
  const span = event.target.closest("#perfSpan button[data-span]");
  if (span) { PERF_SPAN = span.dataset.span; loadPerf(); }
});

/* ------------------------------------------------------------- auction house ---- */
let MARKET = null;
async function loadMarket() {
  MARKET = await getJson("/api/market").catch(error => ({ error: String(error) }));
  renderMarket();
}

function renderMarket() {
  const host = document.getElementById("marketPage");
  if (!host || !MARKET) return;
  const words = SW();
  if (MARKET.error && !MARKET.totals) { host.innerHTML = '<div class="banner">' + esc(serverSays(MARKET.error)) + "</div>"; return; }
  const t = MARKET.totals || {};
  const bot = (MARKET.sellers || []).find(s => s.key === "ahbot");
  const tiles = [[words.mkAuctions, num(t.auctions), num(t.items) + (lang === "fr" ? " objets" : (lang === "zh" ? " 件物品" : " items"))],
    [words.mkValue, null, coins(t.value || 0)], [words.mkBuyout, num(t.withBuyout), ""], [words.mkBids, num(t.withBids), ""],
    [words.mkSoon, num(t.endingSoon), ""], [words.mkBot, bot ? Math.round(bot.auctions / Math.max(1, t.auctions) * 100) + " %" : "0 %", bot ? num(bot.auctions) : ""]];
  const top = (MARKET.top || []).map(a => "<tr><td><span style=\"color:" + QUALITY_COLORS[a.quality] + '">[' + esc(a.name) + "]</span>" +
    (a.ilvl ? ' <span class="meta">' + esc(words.ilvlWord) + ' ' + a.ilvl + "</span>" : "") + '</td><td class="r">' + a.count + '</td><td class="r">' + coins(a.buyout) +
    '</td><td class="r">' + (a.bid ? coins(a.bid) : "–") + '</td><td class="r">' + esc(ago(Date.now() / 1000 - a.left)) +
    "</td><td>" + esc(words.mkHouse[a.house] || a.house) + '</td><td class="meta">' + esc(words.mkSeller[a.seller] || a.seller) + "</td></tr>").join("");
  host.innerHTML = (MARKET.error ? '<div class="banner">' + esc(serverSays(MARKET.error)) + "</div>" : "") +
    '<div class="figures">' + tiles.map(f => '<div class="figure"><div class="label">' + esc(f[0]) + '</div><div class="value num">' +
      (f[1] === null ? f[2] : esc(f[1])) + '</div><div class="foot">' + (f[1] === null ? "" : esc(f[2])) + "</div></div>").join("") + "</div>" +
    '<div class="grid two"><section class="card"><h2>' + esc(words.mkHouses) + '</h2><div class="splits" id="mkHouses"></div>' +
      '<h2 class="later">' + esc(words.mkSellers) + '</h2><div class="splits" id="mkSellers"></div>' +
      '<h2 class="later">' + esc(words.mkQualities) + '</h2><div class="splits" id="mkQualities"></div></section>' +
    '<section class="card"><h2>' + esc(words.mkClasses) + '</h2><div id="mkClasses"></div></section></div>' +
    '<section class="card"><h2>' + esc(words.mkTop) + "</h2>" + (top ? '<div class="scroll"><table><thead><tr><th>' + esc(words.mkItem) +
      '</th><th class="r">' + esc(words.mkCount) + '</th><th class="r">' + esc(words.mkPrice) + '</th><th class="r">' + esc(words.mkBid) +
      '</th><th class="r">' + esc(words.mkLeft) + "</th><th>" + esc(words.mkSide) + "</th><th>" + esc(words.mkFrom) + "</th></tr></thead><tbody>" + top + "</tbody></table></div>"
      : '<p class="empty">' + esc(words.mkEmpty) + "</p>") + "</section>" +
    '<div class="grid wide"><section class="card"><h2>' + esc(words.mkHistory) + '</h2><div class="chart" id="mkHistory"></div></section>' +
    '<section class="card"><h2>' + esc(words.mkBotActions) + '</h2><p class="meta">' + esc(words.mkBotHelp) + '</p><div class="gm-buttons">' +
      '<button class="btn" type="button" data-ahbot="update">' + esc(words.mkUpdate) + '</button><button class="btn" type="button" data-ahbot="reload">' +
      esc(words.mkReload) + '</button><button class="btn" type="button" data-ahbot="empty">' + esc(words.mkEmptyAh) + '</button></div><p class="gm-result" id="mkResult"></p></section></div>';
  const houseColor = { alliance: "var(--alliance)", horde: "var(--horde)", neutral: "var(--gold)" };
  splitBar(document.getElementById("mkHouses"), (MARKET.houses || []).map(h => ({ label: words.mkHouse[h.key] || h.key, count: h.auctions, color: houseColor[h.key] || "var(--gold)" })));
  const sellerColor = { ahbot: "var(--gold)", bots: "var(--realm)", players: "var(--accent)", gone: "var(--text-muted)" };
  splitBar(document.getElementById("mkSellers"), (MARKET.sellers || []).map(s => ({ label: words.mkSeller[s.key] || s.key, count: s.auctions, color: sellerColor[s.key] })));
  splitBar(document.getElementById("mkQualities"), (MARKET.qualities || []).map(q => ({ label: words.mkQuality[q.key] || q.key, count: q.auctions, color: QUALITY_COLORS[q.key] || "#888" })));
  rankedList(document.getElementById("mkClasses"), (MARKET.classes || []).map(c => ({ name: words.mkClass[c.key] || "#" + c.key, auctions: c.auctions, value: c.value })),
    { value: r => r.auctions, unit: lang === "fr" ? "enchères" : (lang === "zh" ? "场拍卖" : "auctions"), line2: r => "", waiting: words.mkEmpty });
  lineChart(document.getElementById("mkHistory"), MARKET.history || [], { value: p => p.auctions, label: words.mkHistory, unit: "" });
}

document.addEventListener("click", async event => {
  const button = event.target.closest("[data-ahbot]");
  if (!button) return;
  const what = button.dataset.ahbot;
  if (what === "empty" && !window.confirm(SW().mkEmptyConfirm)) return;
  const out = document.getElementById("mkResult");
  out.textContent = "…";
  const result = await gmPost({ action: "ahbot", what: what });
  out.className = "gm-result " + (result.ok ? "ok" : "bad");
  out.textContent = (result.ok ? SW().gmDone : SW().gmFailed) + " · " + serverSays(result.answer || result.error || "");
});

/* ---------------- the game's passwords: what the server keeps instead of them ---------------- */
function sha1Bytes(bytes) {
  const size = ((bytes.length + 8 >> 6) + 1) * 64, data = new Uint8Array(size), view = new DataView(data.buffer), w = new Int32Array(80);
  data.set(bytes); data[bytes.length] = 0x80; view.setUint32(size - 4, bytes.length * 8);
  const h = [0x67452301, 0xEFCDAB89 | 0, 0x98BADCFE | 0, 0x10325476, 0xC3D2E1F0 | 0], turn = (x, n) => x << n | x >>> 32 - n;
  for (let at = 0; at < size; at += 64) {
    for (let i = 0; i < 80; i++) w[i] = i < 16 ? view.getInt32(at + i * 4) : turn(w[i - 3] ^ w[i - 8] ^ w[i - 14] ^ w[i - 16], 1);
    let [a, b, c, d, e] = h;
    for (let i = 0; i < 80; i++) {
      const f = i < 20 ? (b & c | ~b & d) + 0x5A827999 : i < 40 ? (b ^ c ^ d) + 0x6ED9EBA1 : i < 60 ? (b & c | b & d | c & d) + 0x8F1BBCDC : (b ^ c ^ d) + 0xCA62C1D6;
      const next = turn(a, 5) + f + e + w[i] | 0;
      e = d; d = c; c = turn(b, 30); b = a; a = next;
    }
    h[0] = h[0] + a | 0; h[1] = h[1] + b | 0; h[2] = h[2] + c | 0; h[3] = h[3] + d | 0; h[4] = h[4] + e | 0;
  }
  const out = new Uint8Array(20), write = new DataView(out.buffer);
  h.forEach((value, i) => write.setInt32(i * 4, value));
  return out;
}
const hexOf = bytes => Array.from(bytes, b => b.toString(16).padStart(2, "0")).join("");
const textBytes = text => new TextEncoder().encode(text);
const sha1Hex = text => hexOf(sha1Bytes(textBytes(text)));
const SRP_N = BigInt("0x894B645E89E1535BBDAD5B8B290650530801B18EBFBF5E8FAB3C82872A3E9BB7");
function powMod(base, exponent) {
  let out = 1n; base %= SRP_N;
  for (; exponent > 0n; exponent >>= 1n) { if (exponent & 1n) out = out * base % SRP_N; base = base * base % SRP_N; }
  return out;
}
const hex64 = value => value.toString(16).padStart(64, "0");
// The game puts only the letters a to z in capitals.
const gameUpper = text => text.replace(/[a-z]/g, c => c.toUpperCase());
function srpX(name, password, salt) {
  const inner = sha1Bytes(textBytes(name + ":" + gameUpper(password))), salted = new Uint8Array(salt.length / 2 + 20);
  for (let i = 0; i < salt.length / 2; i++) salted[i] = parseInt(salt.substr(i * 2, 2), 16);
  salted.set(inner, salt.length / 2);
  return BigInt("0x" + hexOf(sha1Bytes(salted).reverse()));
}

/* ------------------------------------------------------------- game master ---- */
let GMDATA = null, GM_PICK = null, GM_FILTER = "", GM_SAID = 0;
// The mail being made (12 items at most, as the game allows), the last search, and the places .tele knows (read once).
let GM_CART = [], GM_FOUND = [], GM_PLACES = null, GM_TERM = "", GM_COUNT = 1;

// Red counts on the menu (the user, 05/12): Tickets, the tickets no game master answered yet; Reports, the reports that
// came since this browser last opened Reports (a report has no "read" state: it is read only). The GM page refreshes
// them; on other pages they are asked every 30 s, only by those who see the links.
function navBadge(href, count, title) {
  const link = document.querySelector('.nav-link[href="' + href + '"]');
  if (!link) return;
  let badge = link.querySelector(".nav-badge");
  if (!count) { if (badge) badge.remove(); return; }
  if (!badge) { badge = document.createElement("b"); badge.className = "nav-badge"; link.append(badge); }
  badge.textContent = count > 99 ? "99+" : String(count);
  badge.title = title;
}
function reportsSeenKey(data) { return "squidbots-reports-seen-" + ((data.realm || {}).key || "coa"); }
function reportsNewest(rep) {
  const dates = (rep.game || []).concat(rep.surveys || []).map(r => r.at || 0);
  return { at: Math.max(0, ...dates), bug: Math.max(0, ...(rep.bugs || []).map(b => b.id || 0)) };
}
function ticketBadge(data) {
  if (!data || !Array.isArray(data.tickets)) return;
  const waiting = data.tickets.filter(t => !t.answered).length;
  navBadge("#tickets", waiting, SW().gmWaiting(waiting));
  const rep = data.reports;
  if (!rep) return;
  let seen = null;
  try { seen = JSON.parse(localStorage.getItem(reportsSeenKey(data)) || "null"); } catch (error) { /* private window */ }
  if (VIEW === "reports") {                 // opened: what is there now is seen
    seen = reportsNewest(rep);
    try { localStorage.setItem(reportsSeenKey(data), JSON.stringify(seen)); } catch (error) { /* private window */ }
  }
  seen = seen || { at: 0, bug: 0 };
  const fresh = (rep.game || []).concat(rep.surveys || []).filter(r => !r.closed && (r.at || 0) > seen.at).length +
    (rep.bugs || []).filter(b => !b.closed && (b.id || 0) > seen.bug).length;
  navBadge("#reports", fresh, SW().gmNewReports(fresh));
}
async function pollTickets() {
  const link = document.querySelector('.nav-link[href="#tickets"]');
  if (!link || document.hidden || PAGE === "gm" || link.closest("[hidden]")) return;
  ticketBadge(await getJson("/api/gm").catch(() => null));
}
setTimeout(pollTickets, 3000);
setInterval(pollTickets, 30000);

async function loadGm(byItself) {
  const data = await getJson("/api/gm").catch(error => ({ error: String(error) }));
  if (byItself && gmBusy()) return;       // someone began to write while the answer was on its way
  GMDATA = data;
  ticketBadge(GMDATA);
  if (GMDATA.world && GMDATA.world.countdown) GMDATA.world.ends = Date.now() + GMDATA.world.countdown.left * 1000;
  renderGm();
}
// The page is drawn again now and then: never under someone who is writing, confirming or reading an answer.
function gmBusy() {
  const host = document.getElementById("gmPage");
  return Date.now() - GM_SAID < 20000 || gmSaving() || !!document.querySelector("dialog[open]") || !!host.querySelector("details[open]") || !!host.querySelector("input:focus, textarea:focus, select:focus") ||
    [...host.querySelectorAll(".scroll, .gm-journal")].some(list => list.scrollTop > 0) ||
    // A box to tick has no text of its own ("on" against ""): what counts is whether it was ticked or unticked.
    [...host.querySelectorAll("textarea, input")].some(field => field.type === "checkbox" ? field.checked !== field.defaultChecked : field.value !== field.defaultValue) ||
    [...host.querySelectorAll("select")].some(list => !list.options[list.selectedIndex].defaultSelected);
}
const gmLeft = () => { const s = Math.max(0, Math.round((GMDATA.world.ends - Date.now()) / 1000)); return Math.floor(s / 60) + ":" + String(s % 60).padStart(2, "0"); };
setInterval(() => {
  const clock = document.getElementById("gmLeft");
  if (clock && GMDATA && GMDATA.world) clock.textContent = gmLeft();
}, 1000);

function gmWorldHtml() {
  const words = SW(), world = GMDATA.world || {}, count = world.countdown;
  const body = count && count.phase === "countdown"
    ? '<p class="gm-count">' + esc(words.gmCounting[count.kind]) + ' <b class="num" id="gmLeft">' + gmLeft() + '</b></p><div class="gm-row"><button class="btn" type="button" data-gm="cancelstop">' + esc(words.gmCancelStop) + "</button></div>"
    : count ? '<p class="gm-count">' + esc(count.phase === "starting" ? words.gmStarting : words.gmStopping) + "</p>"
    : !world.ready ? '<p class="meta">' + esc(words.gmWorldNo) + "</p>"
    : '<p class="meta">' + esc(words.gmWorldHelp + " " + words.gmStarts[world.starts]) + '</p><div class="gm-row"><label class="gm-what" for="gmDelay">' + esc(words.gmIn) + '</label><select id="gmDelay">' +
      world.delays.map(m => '<option value="' + m + '"' + (m === 5 ? " selected" : "") + ">" + esc(words.gmDelay(m)) + "</option>").join("") +
      '</select><button class="btn" type="button" data-gm="restart">' + esc(words.gmRestart) + '</button><button class="btn" type="button" data-gm="stop">' + esc(words.gmStop) + "</button></div>";
  return '<section class="card gm-world"><h2>' + esc(words.gmWorld) + "</h2>" + body + '<p class="gm-result" id="gmWorldResult"></p>' + gmPlanHtml() + "</section>";
}

function gmPlanHtml() {
  const words = SW(), world = GMDATA.world || {}, plan = world.schedule;
  const days = list => list.length === 7 ? "" : list.map(d => words.gmDays[d]).join(" ");
  const said = plan && plan.on ? words.gmPlanEvery(days(plan.days) || "", plan.time, words.gmDelay(plan.warn)).trim() + (plan.next ? " · " + words.gmPlanNext + " " + when(plan.next) : "") : words.gmPlanOff;
  const head = '<h3 class="gm-what">' + esc(words.gmPlan) + '</h3><p class="meta" id="gmPlanSaid">' + esc(said) + "</p>";
  if (typeof ME === "object" && !ME.may.includes("schedule")) return head;
  const p = plan || { on: false, time: "05:00", days: [0, 1, 2, 3, 4, 5, 6], warn: 10 };
  return head + '<div class="gm-plan"><label><input type="checkbox" id="gmPlanOn"' + (p.on ? " checked" : "") + "> " + esc(words.gmPlanOn) + "</label> " +
    words.gmDays.map((d, i) => '<label><input type="checkbox" data-plan-day="' + i + '"' + (p.days.includes(i) ? " checked" : "") + "> " + esc(d) + "</label>").join(" ") +
    ' <label>' + esc(words.gmPlanAt) + ' <input type="time" id="gmPlanTime" value="' + esc(p.time) + '"></label> <label>' + esc(words.gmPlanWarn) + ' <select id="gmPlanWarn">' +
    world.delays.map(m => '<option value="' + m + '"' + (m === p.warn ? " selected" : "") + ">" + esc(words.gmDelay(m)) + "</option>").join("") + "</select></label> " +
    '<button class="btn small" type="button" data-gm="schedule">' + esc(words.gmPlanSave) + "</button></div>";
}

function gmTicketsHtml() {
  const words = SW(), tickets = GMDATA.tickets || [];
  return '<section class="card gm-tickets"><h2>' + esc(words.gmTickets) + (tickets.length ? " (" + tickets.length + ")" : "") + ' <span class="sub">' + esc(words.gmTicketsHelp) + "</span></h2>" +
    (tickets.length ? "<ul>" + tickets.map(t => '<li data-ticket="' + t.id + '"><div><b>#' + t.id + " " + esc(t.title) + "</b> " + (t.answered ? '<span class="tag">' + esc(words.gmAnswered) + "</span> " : "") +
      '<span class="meta">' + esc([t.name, t.online ? words.gmNow : "", t.zoneName, when(t.at)].filter(Boolean).join(" · ")) + '</span></div>' + t.said.map(m => '<p class="gm-said' + (m.gm ? " gm" : "") + '"><b>' + esc(m.who) + "</b>" + (m.note ? ' <span class="tag">' + esc(words.gmIsNote) + "</span>" : "") + " " + esc(m.text) + "</p>").join("") +
      '<textarea data-field="answer" rows="2" maxlength="1000" aria-label="' + esc(words.gmAnswer) + '" placeholder="' + esc(words.gmAnswer) + '"></textarea>' +
      '<div class="gm-row"><button class="btn small" type="button" data-gm="ticketanswer">' + esc(words.gmSendAnswer) + '</button><button class="btn small" type="button" data-gm="ticketclose">' + esc(words.gmCloseTicket) + "</button></div>" +
      '<div class="gm-row"><input type="text" data-field="note" maxlength="255" aria-label="' + esc(words.gmNote) + '" placeholder="' + esc(words.gmNote) + '">' +
      '<button class="btn small" type="button" data-gm="ticketnote">' + esc(words.gmSaveNote) + "</button></div></li>").join("") + "</ul>"
      : '<p class="empty">' + esc(words.gmNoTicket) + "</p>") + '<p class="gm-result" id="gmTicketResult"></p></section>';
}

// One part of the GM page at a time, each its own entry in the menu (static/dashboard.js VIEWS); the GM activity is its own card.
function gmViews(host, words, waiting, online) {
  const mark = (selector, view) => { for (const node of host.querySelectorAll(selector)) node.dataset.view = view; };
  mark(".gm-console", "gm"); mark(".gm-world", "control"); mark(".gm-tickets", "tickets"); mark(".gm-reports", "reports");
  mark(".gm-account", "accounts"); mark(".grid.wide", "online");
  const title = host.querySelector("h2.later"), list = host.querySelector(".gm-journal");
  if (title && list) {
    const card = document.createElement("section");
    card.className = "card gm-activity";
    card.dataset.view = "activity";
    title.classList.remove("later");
    card.append(title, list);
    host.append(card);
  }
  host.insertAdjacentHTML("afterbegin", waiting || !online ? '<p class="banner gm-why">' + esc(waiting ? words.gmNotReadyWhy : words.gmOffline) + "</p>" : "");
  gmShowView();
}
function gmShowView() {
  const host = document.getElementById("gmPage");
  if (!host) return;
  const view = typeof VIEW === "string" && typeof VIEWS === "object" && VIEWS[VIEW] === "gm" ? VIEW : "gm";
  for (const node of host.children) {
    if (node.dataset.view) node.hidden = node.dataset.view !== view;
    if (node.classList.contains("gm-why")) node.hidden = view === "gm" || view === "livechat";   // the live chat asks no console
  }
}

function gmReportsHtml() {
  const words = SW(), rep = GMDATA.reports || {}, errors = rep.errors || {};
  const game = rep.game || [], bugs = rep.bugs || [], surveys = rep.surveys || [];
  const part = (name, title, items) => (items || errors[name]) ? '<h3 class="gm-what">' + esc(title) + (items ? " (" + items + ")" : "") + "</h3>" +
    (errors[name] ? '<p class="meta bad">' + esc(words.gmRepUnreadable + " · " + serverSays(errors[name])) + "</p>" : "") : "";
  const issue = n => n == null ? "" : rep.issues ? ' <a href="' + esc(rep.issues + n) + '" target="_blank" rel="noopener noreferrer">' + esc(words.gmRepIssue(n)) + "</a>" : " " + esc(words.gmRepIssue(n));
  const text = t => t ? '<p class="gm-said">' + esc(t) + "</p>" : "";
  // Each report: a Close button, or, once closed, who closed it and Reopen. The closed ones are folded under the open ones.
  const item = (kind, id, head, rest, closed) => '<li data-report="' + esc(kind + ":" + id) + '"><div>' + head +
    (closed ? ' <span class="meta">' + esc(words.gmRepClosedBy(closed.by, closed.at ? when(closed.at) : "")) + '</span> <button class="btn small" type="button" data-gm="reportopen">' + esc(words.gmRepReopen) + "</button>"
      : ' <button class="btn small" type="button" data-gm="reportclose">' + esc(words.gmRepClose) + "</button>") + "</div>" + rest + "</li>";
  const list = rows => {
    const open = rows.filter(r => !r.row.closed), shut = rows.filter(r => r.row.closed);
    return (open.length ? "<ul>" + open.map(r => r.html).join("") + "</ul>" : "") +
      (shut.length ? '<details class="gm-closed"><summary>' + esc(words.gmRepClosedList(shut.length)) + "</summary><ul>" + shut.map(r => r.html).join("") + "</ul></details>" : "");
  };
  const openCount = rows => rows.filter(r => !r.closed).length;
  const body =
    part("game", words.gmRepWindow, openCount(game)) + list(game.map(r => ({ row: r, html: item("game", r.key, "<b>" + esc(r.title || r.key) + '</b> <span class="tag">' +
      esc(words.gmRepState[r.state] || r.state) + "</span>" + issue(r.issue) + ' <span class="meta">' + esc(r.at ? when(r.at) : "") + "</span>", text(r.text), r.closed) }))) +
    part("bugs", words.gmRepBugs, openCount(bugs)) + list(bugs.map(b => ({ row: b, html: item("bugs", b.id, "<b>#" + b.id + "</b> " + (b.kind ? '<span class="tag">' + esc(b.kind) + "</span> " : "") +
      (b.closed ? "" : '<span class="meta">' + esc(b.open ? words.gmRepOpen : words.gmRepClosed) + "</span>"), text(b.text) + (b.comment ? '<p class="gm-said gm">' + esc(b.comment) + "</p>" : ""), b.closed) }))) +
    part("surveys", words.gmRepSurveys, openCount(surveys)) + list(surveys.map(v => ({ row: v, html: item("surveys", v.id, "<b>" + esc(v.name || "#" + v.id) + '</b> <span class="meta">' + esc(v.at ? when(v.at) : "") + "</span>",
      (v.answers.length ? '<p class="meta">' + esc(v.answers.map(x => words.gmRepAnswer(x.question, x.answer) + (x.comment ? " (" + x.comment + ")" : "")).join(" · ")) + "</p>" : "") + text(v.comment), v.closed) })));
  return '<section class="card gm-tickets gm-reports"><h2>' + esc(words.gmReports) + ' <span class="sub">' + esc(words.gmReportsHelp) + "</span></h2>" +
    '<p class="gm-result" id="gmReportResult" role="status"></p>' + (body || '<p class="empty">' + esc(words.gmNoReport) + "</p>") + "</section>";
}

function gmAccountHtml() {
  const words = SW(), most = typeof ME === "object" ? (ME.level > 2 ? 4 : 1) : 4;
  const field = (id, label) => '<input id="' + id + '" type="text" maxlength="16" autocomplete="off" spellcheck="false" placeholder="' + esc(label) + '" aria-label="' + esc(label) + '">';
  return '<section class="card gm-account"><h2>' + esc(words.gmNewAccount) + ' <span class="sub">' + esc(words.gmNewHelp) + '</span></h2><div class="gm-row">' +
    field("gmNewName", words.gmNewName) + field("gmNewPassword", words.gmNewPassword) + '<select id="gmNewLevel" aria-label="' + esc(words.gmGmLevel) + '">' +
    words.gmGmLevels.slice(0, most).map((label, i) => '<option value="' + i + '"' + (i ? "" : " selected") + ">" + esc(label) + "</option>").join("") +
    '</select><button class="btn" type="button" data-gm="newaccount">' + esc(words.gmCreate) + '</button></div><p class="gm-result" id="gmAccountResult" role="status"></p></section>';
}
// The account's name and what the game keeps for its password, or null.
function gmNewAccount(name, password) {
  name = gameUpper(name.trim());
  if (!/^[A-Z0-9]{3,16}$/.test(name) || !/^[A-Za-z0-9]{8,16}$/.test(password) || gameUpper(password) === name) return null;
  const salt = hexOf(crypto.getRandomValues(new Uint8Array(32)));
  return { name: name, salt: salt, verifier: hex64(powMod(7n, srpX(name, password, salt))) };
}

async function gmPost(body) {
  try {
    const answer = await fetch("/api/gm", { method: "POST", headers: { "Content-Type": "application/json" }, body: JSON.stringify(body) });
    return await answer.json();
  } catch (error) {
    return { ok: false, error: String(error) };
  }
}

function gmClassName(id) {
  const names = (LAST && LAST.classNames) || {};
  return names[id] || "#" + id;
}

function renderGm() {
  const host = document.getElementById("gmPage");
  if (!host || !GMDATA) return;
  const words = SW();
  if (GMDATA.error && !GMDATA.players) { host.innerHTML = '<div class="banner">' + esc(/GM tools are turned off/.test(GMDATA.error) ? SW().gmOffTools : serverSays(GMDATA.error)) + "</div>"; return; }
  const players = (GMDATA.players || []).filter(p => !GM_FILTER || (p.name + " " + p.account).toLowerCase().includes(GM_FILTER));
  const rows = players.map(p => '<tr class="' + (p.online ? "" : "offline") + (GM_PICK === p.name ? " picked" : "") + '" data-gm-pick="' + esc(p.name) + '">' +
    '<td><span class="name">' + esc(p.name) + "</span>" + (p.banned ? ' <span class="tag bad">' + esc(words.gmBanned) + "</span>" : "") +
    (p.muted ? ' <span class="tag warn">' + esc(words.gmMuted) + "</span>" : "") + (p.gm ? ' <span class="tag">' + esc(words.gmGmLevels[p.gm] || "GM " + p.gm) + "</span>" : "") +
    '<div class="meta">' + esc(gmClassName(p.cls)) + " · " + esc(raceName(p.race)) + (p.zoneName ? " · " + esc(p.zoneName) : "") + "</div></td>" +
    '<td class="r num">' + p.level + "</td><td>" + esc(p.account) + '</td><td class="r">' + (p.online ? '<span class="dot"></span> ' + esc(words.gmNow) : p.lastSeen ? esc(ago(p.lastSeen)) : "–") + "</td></tr>").join("");
  const pick = (GMDATA.players || []).find(p => p.name === GM_PICK);
  const journal = (GMDATA.journal || []).map(j => '<li class="' + (j.ok ? "ok" : "bad") + '"><span class="when num">' + esc(when(j.ts)) +
    "</span> " + (j.by ? "<b>" + esc(j.by) + "</b> " : "") + "<code>" + esc(j.command) + "</code>" + (j.answer ? '<div class="meta">' + esc(j.answer.slice(0, 220)) + "</div>" : "") + "</li>").join("");
  const online = !!GMDATA.console, waiting = online && GMDATA.consoleReady === false;
  host.innerHTML =
    '<section class="card gm-console"><h2>' + esc(words.gmConsole) + ' <span class="sub"><span class="dot ' + (online && !waiting ? "" : "off") + '"></span> ' +
      esc(waiting ? words.gmNotReady : online ? words.gmOn(GMDATA.raPort) : words.gmOffline) + "</span></h2>" +
      (waiting ? '<p class="banner" id="gmNotReady">' + esc(words.gmNotReadyWhy) + "</p>" : "") +
      '<label class="gm-label" for="gmText">' + esc(words.gmMessage) + '</label><textarea id="gmText" rows="2" maxlength="200"></textarea>' +
      '<div class="gm-buttons"><button class="btn" type="button" data-gm="announce">' + esc(words.gmAnnounce) + '</button>' +
      '<button class="btn" type="button" data-gm="notify">' + esc(words.gmNotify) + '</button>' +
      '<button class="btn" type="button" data-gm="saveall">' + esc(words.gmSave) + '</button><span class="meta">' + esc(words.gmMessageHelp) + "</span></div>" +
      '<p class="gm-result" id="gmResult"></p></section>' + gmWorldHtml() + gmTicketsHtml() + gmReportsHtml() + gmAccountHtml() +
    '<div class="grid wide"><section class="card"><h2>' + esc(words.gmPlayers) + ' <span class="sub">' + esc(words.gmPlayersHelp) + "</span></h2>" +
      '<input class="gm-filter" id="gmFilter" type="search" placeholder="' + esc(words.gmFilter) + '" value="' + esc(GM_FILTER) + '">' +
      (rows ? '<div class="scroll"><table class="gm-table"><thead><tr><th>' + esc(words.gmName) + '</th><th class="r">' + esc(words.gmLevel) +
        "</th><th>" + esc(words.gmAccount) + '</th><th class="r">' + esc(words.gmLastSeen) + "</th></tr></thead><tbody>" + rows + "</tbody></table></div>"
        : '<p class="empty">' + esc(words.gmNone) + "</p>") + "</section>" +
    '<section class="card gm-actions">' + (pick ? gmActionsHtml(pick) : '<h2>' + esc(words.gmActions.replace(/\s+$/, "")) + '</h2><p class="empty">' + esc(words.gmPick) + "</p>") +
      '<h2 class="later">' + esc(words.gmJournal) + '</h2><ul class="gm-journal">' + (journal || '<li class="empty">' + esc(words.gmJournalEmpty) + "</li>") + "</ul></section></div>";
  gmViews(host, words, waiting, online);
  if (waiting || !online) host.querySelectorAll("[data-gm]").forEach(button => {   // every action goes through the console
    if (!["cancelstop", "schedule", "reportclose", "reportopen"].includes(button.dataset.gm)) { button.disabled = true; button.title = waiting ? words.gmNotReadyWhy : words.gmOffline; }
  });
  if (gmSaving()) host.querySelector('[data-gm="saveall"]').disabled = true;
  const filter = document.getElementById("gmFilter");
  filter.addEventListener("input", () => {
    GM_FILTER = filter.value.trim().toLowerCase();
    const at = filter.selectionStart;
    renderGm();
    const again = document.getElementById("gmFilter");
    again.focus();
    again.setSelectionRange(at, at);
  });
}

function gmActionsHtml(p) {
  const words = SW();
  if (GM_PLACES === null) setTimeout(gmLoadPlaces);
  const field = (id, label, type, extra) => '<input id="' + id + '" type="' + (type || "text") + '" placeholder="' + esc(label) + '" aria-label="' + esc(label) + '"' + (extra || "") + ">";
  return "<h2>" + esc(words.gmActions) + '<span class="gold">' + esc(p.name) + '</span> <span class="sub">' + esc(p.account) + "</span></h2>" +
    '<div class="gm-row"><button class="btn small" data-gm="kick">' + esc(words.gmKick) + '</button><button class="btn small" data-gm="revive">' + esc(words.gmRevive) + "</button></div>" +
    '<div class="gm-row"><span class="gm-what">' + esc(words.gmUnstuck) + '</span><button class="btn small" data-gm="unstuck" data-where="inn">' + esc(words.gmInn) +
      '</button><button class="btn small" data-gm="unstuck" data-where="graveyard">' + esc(words.gmGraveyard) + '</button><button class="btn small" data-gm="unstuck" data-where="startzone">' + esc(words.gmStart) + "</button></div>" +
    '<div class="gm-row">' + field("gmMinutes", words.gmMinutes, "number", ' min="1" max="10080" value="15"') + field("gmMuteReason", words.gmReason) +
      '<button class="btn small" data-gm="mute">' + esc(words.gmMute) + '</button><button class="btn small" data-gm="unmute">' + esc(words.gmUnmute) + "</button></div>" +
    '<div class="gm-row">' + field("gmLevelValue", words.gmLevel, "number", ' min="1" max="80" value="' + p.level + '"') + '<button class="btn small" data-gm="level">' + esc(words.gmSetLevel) + "</button></div>" +
    '<div class="gm-row">' + field("gmGoldValue", "or / gold", "number", ' min="1" max="100000" value="100"') + '<button class="btn small" data-gm="money">' + esc(words.gmGold) + "</button></div>" +
    '<div class="gm-row">' + field("gmPlace", words.gmPlace, "text", ' list="gmPlaces" maxlength="64" autocomplete="off"') +
      '<datalist id="gmPlaces">' + (GM_PLACES || []).map(name => '<option value="' + esc(name) + '">').join("") + "</datalist>" +
      '<button class="btn small" data-gm="teleport">' + esc(words.gmTeleport) + "</button></div>" +
    '<div class="gm-row">' + field("gmItemValue", words.gmItemId, "text", ' maxlength="60" value="' + esc(GM_TERM) + '"') + '<button class="btn small" data-gm-find>' + esc(words.gmFind) + "</button>" +
      field("gmItemCount", words.gmCount, "number", ' min="1" max="200" value="' + GM_COUNT + '"') + "</div>" +
    '<div class="gm-row" id="gmFound">' + gmFoundHtml() + "</div>" +
    '<div class="gm-row"><span class="gm-what">' + esc(words.gmMail) + "</span>" + (GM_CART.length ? GM_CART.map((item, i) =>
      '<span class="gm-attach">' + esc(item.name) + " ×" + item.count + ' <button class="btn small" data-gm-drop="' + i + '" aria-label="' + esc(words.gmDrop) + '">×</button></span>').join("") :
      '<span class="sub">' + esc(words.gmMailEmpty) + "</span>") +
      '<button class="btn small" data-gm="items">' + esc(words.gmItem) + "</button></div>" +
    '<div class="gm-row danger">' + field("gmBanDuration", words.gmDuration, "text", ' value="1d"') + field("gmBanReason", words.gmReason) +
      '<button class="btn small" data-gm="ban">' + esc(words.gmBan) + '</button><button class="btn small" data-gm="unban">' + esc(words.gmUnban) + "</button></div>" +
    '<div class="gm-row danger"><select id="gmLevelGm" aria-label="' + esc(words.gmGmLevel) + '">' + words.gmGmLevels.map((label, i) =>
      '<option value="' + i + '"' + (i === p.gm ? " selected" : "") + ">" + i + " · " + esc(label) + "</option>").join("") +
      '</select><button class="btn small" data-gm="gmlevel">' + esc(words.gmGmLevel) + "</button></div>" +
    '<p class="gm-result" id="gmPickResult"></p>';
}

function gmFoundHtml() {
  return GM_FOUND.map(item => '<button class="btn small q' + item.quality + '" data-gm-add="' + item.id + '" title="#' + item.id + " · " + item.level + '">+ ' +
    esc(item.name) + "</button>").join("");
}

// The places .tele knows, once: the list fills the teleport field's suggestions.
async function gmLoadPlaces() {
  if (GM_PLACES !== null) return;
  GM_PLACES = [];
  try { GM_PLACES = (await getJson("/api/gm/find?places=1")).places || []; } catch (error) { GM_PLACES = []; }
  const list = document.getElementById("gmPlaces");
  if (list) list.innerHTML = GM_PLACES.map(name => '<option value="' + esc(name) + '">').join("");
}

document.addEventListener("click", async event => {
  const find = event.target.closest("[data-gm-find]"), add = event.target.closest("[data-gm-add]"), drop = event.target.closest("[data-gm-drop]");
  if (!find && !add && !drop) return;
  const words = SW(), out = document.getElementById("gmPickResult");
  if (find) {
    const term = GM_TERM = ((document.getElementById("gmItemValue") || {}).value || "").trim();
    const answer = await getJson("/api/gm/find?items=" + encodeURIComponent(term)).catch(error => ({ error: String(error) }));
    GM_FOUND = answer.items || [];
    if (out) { out.className = "gm-result" + (answer.error ? " bad" : ""); out.textContent = (answer.error && serverSays(answer.error)) || (GM_FOUND.length ? "" : words.gmFindNone); }
    const found = document.getElementById("gmFound");
    if (found) found.innerHTML = gmFoundHtml();
    return;
  }
  if (add) {
    const item = GM_FOUND.find(v => String(v.id) === add.dataset.gmAdd);
    const count = GM_COUNT = Math.max(1, Math.min(200, Number((document.getElementById("gmItemCount") || {}).value) || 1));
    const already = item && GM_CART.find(v => v.id === item.id);
    if (already) already.count = Math.min(200, already.count + count);
    else if (item && GM_CART.length < 12) GM_CART.push({ id: item.id, name: item.name, count: count });
  } else GM_CART.splice(Number(drop.dataset.gmDrop), 1);
  renderGm();
});

// Asked in the page itself: a browser may hide its own question boxes, and then nothing would happen.
function gmAsk(text) {
  const box = document.createElement("dialog"), french = lang === "fr";
  box.className = "access-dialog";
  box.innerHTML = '<form method="dialog"><p>' + esc(text) + '</p><div class="gm-buttons"><button class="btn" value="yes">' + (french ? "Confirmer" : "Confirm") +
    '</button><button class="btn small" value="">' + (french ? "Annuler" : "Cancel") + "</button></div></form>";
  document.body.append(box);
  box.showModal();
  return new Promise(done => box.addEventListener("close", () => { box.remove(); done(box.returnValue === "yes"); }));
}
// The save of every character, by realm: until when its button stays off, so that a second save never follows the first.
const GM_SAVES = {}, gmSaving = () => Date.now() < (GM_SAVES[REALM] || 0);
function gmSaveAgain() {       // the page may not be drawn again by itself: the button comes back on its own, unless the console is silent
  const save = document.querySelector('[data-gm="saveall"]');
  if (save && !gmSaving() && GMDATA && GMDATA.console && GMDATA.consoleReady !== false) { save.disabled = false; save.title = ""; }
}
const GM_CONFIRM = ["kick", "teleport", "ban", "gmlevel", "level", "money", "items", "mute", "ticketclose", "restart", "stop"];
document.addEventListener("click", async event => {
  const row = event.target.closest("[data-gm-pick]");
  if (row) { GM_PICK = row.dataset.gmPick; renderGm(); return; }
  const button = event.target.closest("[data-gm]");
  if (!button || !GMDATA) return;
  const action = button.dataset.gm, words = SW();
  const value = id => (document.getElementById(id) || {}).value;
  const pick = (GMDATA.players || []).find(p => p.name === GM_PICK) || {};
  const body = { action: action, guid: pick.guid, account: pick.account };
  if (action === "announce" || action === "notify") body.text = value("gmText");
  if (action === "unstuck") body.where = button.dataset.where;
  if (action === "mute") { body.minutes = value("gmMinutes"); body.reason = value("gmMuteReason"); }
  if (action === "level") body.level = value("gmLevelValue");
  if (action === "money") body.gold = value("gmGoldValue");
  if (action === "items") {
    // The mail made with Find and Add; a bare item number with nothing added sends that one item, as before.
    if (GM_CART.length) body.items = GM_CART.map(item => ({ item: item.id, count: item.count }));
    else { body.item = value("gmItemValue"); body.count = value("gmItemCount"); }
  }
  if (action === "teleport") {
    body.place = (value("gmPlace") || "").trim();
    if (GM_PLACES && GM_PLACES.length && !GM_PLACES.includes(body.place)) {
      const said = document.getElementById("gmPickResult");
      said.className = "gm-result bad";
      said.textContent = words.gmPlaceBad;
      return;
    }
  }
  if (action === "ban") { body.duration = value("gmBanDuration"); body.reason = value("gmBanReason"); }
  if (action === "gmlevel") body.level = value("gmLevelGm");
  const ticket = button.closest("[data-ticket]"), world = ["restart", "stop", "cancelstop", "schedule"].includes(action);
  const report = button.closest("[data-report]");
  if (action === "newaccount") {
    const made = gmNewAccount(value("gmNewName"), value("gmNewPassword")), said = document.getElementById("gmAccountResult");
    if (!made) { said.className = "gm-result bad"; said.textContent = words.gmNewBad; return; }
    Object.assign(body, made, { level: Number(value("gmNewLevel")), guid: undefined, account: undefined });
    if (body.level === 3 && !(await gmAsk(words.gmAdminConfirm(made.name)))) return;
  }
  let about = pick.name || "";
  if (ticket) {
    body.ticket = Number(ticket.dataset.ticket);
    body.text = ticket.querySelector('[data-field="' + (action === "ticketnote" ? "note" : "answer") + '"]').value;
    about = "#" + body.ticket;
  }
  if (report) {
    const [kind, id] = report.dataset.report.split(/:(.*)/);
    Object.assign(body, { kind: kind, id: id, guid: undefined, account: undefined });
  }
  if (world && action !== "schedule") { body.minutes = Number(value("gmDelay") || 0); body.lang = lang; about = words.gmDelay(body.minutes); }
  if (action === "schedule") {
    Object.assign(body, { on: document.getElementById("gmPlanOn").checked, time: value("gmPlanTime"), warn: Number(value("gmPlanWarn")),
      days: [...document.querySelectorAll("[data-plan-day]")].filter(box => box.checked).map(box => Number(box.dataset.planDay)), guid: undefined, account: undefined });
  }
  if (action === "saveall" && !(await gmAsk(words.gmSaveConfirm))) return;
  if (action === "saveall" && gmSaving()) return;      // one was sent while this question was open
  if (GM_CONFIRM.includes(action) && !(await gmAsk(words.gmConfirm(button.textContent, about)))) return;
  const out = document.getElementById(action === "newaccount" ? "gmAccountResult" : world ? "gmWorldResult" : ticket ? "gmTicketResult" : report ? "gmReportResult" : ["announce", "notify", "saveall"].includes(action) ? "gmResult" : "gmPickResult");
  out.className = "gm-result";
  out.textContent = "…";
  button.disabled = true;
  const realm = REALM;
  if (action === "saveall") { GM_SAVES[realm] = Date.now() + 60000; setTimeout(gmSaveAgain, 60100); }
  const result = await gmPost(body);
  GM_SAID = Date.now();
  if (action === "saveall" && !result.ok && !result.sent) delete GM_SAVES[realm];      // refused, or never sent: it may be tried again
  button.disabled = action === "saveall" && gmSaving();
  out.className = "gm-result " + (result.ok ? "ok" : result.sent ? "" : "bad");
  out.textContent = result.sent ? words.gmSaveSent : (result.ok ? words.gmDone : words.gmFailed) + " · " + serverSays(result.answer || result.error || "");
  if (action === "items" && result.ok) GM_CART = [];
  if (action === "newaccount" && !result.ok) return;                       // what was written stays, to be put right
  const keep = out.textContent, keepClass = out.className, keepId = out.id;
  await loadGm();
  const again = document.getElementById(keepId);
  if (again) { again.textContent = keep; again.className = keepClass; }
});

/* ---------------- live chat (moderators) and the server's logs (administrators) ---------------- */
// Zones of their own, beside the GM page: its drawing every 10 s leaves them alone. The live chat is the GM page's
// "livechat" view; the logs end Server control. The server checks each level again (webapp/access.py).
const ZONE_WORDS = {
  en: { chatTitle: "Live chat", chatHelp: "What is said in the game, newest first, read again every 5 s.",
    chatPlayers: "Players only (no bots)", chatPlayersHelp: "Your alts are on players' accounts: they stay in the list.",
    chatAll: "All", chatSay: "Say & yell", chatWhisper: "Whispers", chatChannels: "Channels, party, guild", chatSearch: "Search a name or a word",
    chatNone: "Nothing said yet.", chatQuiet: "No line matches.", chatNoPlayers: "No player line yet.",
    chatRecordOff: "The players' chat is not recorded: Live chat shows the bots only.", chatRecordGo: "Record the players' chat",
    chatRecordOffShared: "The players' chat is not recorded: Live chat shows the bots only. An administrator turns it on from Live chat on the server PC's dashboard.",
    chatRecordSoon: "The players' chat is recorded from the game server's next start.",
    chatRecordDone: "Done: the players' chat is recorded now.", chatRecordLater: "Saved: a world that did not answer its console records it from its next start.", chatTo: n => "to " + n, chatNoWhispers: "The players' whispers are not shown on this page.",
    chatKinds: { say: "say", yell: "yell", whisper: "whisper", party: "party", guild: "guild", channel: "channel", offscreen: "emote", other: "other" },
    logsTitle: "Server logs", logsHelp: "The end of one of the server's journals, newest line at the bottom.", logsSearch: "Filter the lines",
    logsBad: "Errors and warnings only", logsAuto: "Read again every 15 s", logsLines: n => n + " lines", logsNone: "No line.",
    logsNoFile: "The server has written no journal yet.", logsRead: "Read", size: n => n < 1048576 ? Math.max(1, Math.round(n / 1024)) + " KB" : (n / 1048576).toFixed(1) + " MB" },
  fr: { chatTitle: "Chat en direct", chatHelp: "Ce qui se dit en jeu, le plus récent en haut, relu toutes les 5 s.",
    chatPlayers: "Joueurs seulement (sans les bots)", chatPlayersHelp: "Vos alts sont sur des comptes de joueurs : elles restent dans la liste.",
    chatAll: "Tout", chatSay: "Dire et crier", chatWhisper: "Chuchotements", chatChannels: "Canaux, groupe, guilde", chatSearch: "Chercher un nom ou un mot",
    chatNone: "Rien n'a encore été dit.", chatQuiet: "Aucune ligne ne correspond.", chatNoPlayers: "Aucune ligne de joueur pour l'instant.",
    chatRecordOff: "Le chat des joueurs n'est pas enregistré : Live chat ne montre que les bots.", chatRecordGo: "Enregistrer le chat des joueurs",
    chatRecordOffShared: "Le chat des joueurs n'est pas enregistré : Live chat ne montre que les bots. Un administrateur l'active depuis Live chat sur le dashboard du PC du serveur.",
    chatRecordSoon: "Le chat des joueurs sera enregistré au prochain démarrage du serveur de jeu.",
    chatRecordDone: "C'est fait : le chat des joueurs est enregistré.", chatRecordLater: "Enregistré : un monde qui n'a pas répondu à sa console l'enregistrera à son prochain démarrage.", chatTo: n => "à " + n, chatNoWhispers: "Les chuchotements des joueurs ne sont pas montrés sur cette page.",
    chatKinds: { say: "dit", yell: "crie", whisper: "chuchote", party: "groupe", guild: "guilde", channel: "canal", offscreen: "emote", other: "autre" },
    logsTitle: "Journaux du serveur", logsHelp: "La fin d'un des journaux du serveur, la ligne la plus récente en bas.", logsSearch: "Filtrer les lignes",
    logsBad: "Erreurs et alertes seulement", logsAuto: "Relire toutes les 15 s", logsLines: n => n + " lignes", logsNone: "Aucune ligne.",
    logsNoFile: "Le serveur n'a encore écrit aucun journal.", logsRead: "Lire", size: n => n < 1048576 ? Math.max(1, Math.round(n / 1024)) + " Ko" : (n / 1048576).toFixed(1).replace(".", ",") + " Mo" },
  //By leewheel 20261207 上游 3.4.4 新增「在本机页面一键开启玩家聊天记录」后，第二套词表（实时聊天 / 服务器日志）补中文
  zh: { chatTitle: "实时聊天", chatHelp: "游戏内最近的发言，最新的在最上面，每 5 秒刷新一次。",
    chatPlayers: "只看玩家（不含机器人）", chatPlayersHelp: "你的小号挂在玩家账号上，所以仍然会出现在列表里。",
    chatAll: "全部", chatSay: "说与喊", chatWhisper: "密语", chatChannels: "频道、小队、公会", chatSearch: "搜索名字或内容",
    chatNone: "还没有人说话。", chatQuiet: "没有符合条件的内容。", chatNoPlayers: "还没有玩家的发言。",
    chatRecordOff: "玩家聊天还没有开启记录：实时聊天只能看到机器人。", chatRecordGo: "开启玩家聊天记录",
    chatRecordOffShared: "玩家聊天还没有开启记录：实时聊天只能看到机器人。请管理员在服务器电脑的仪表盘上、于「实时聊天」页开启。",
    chatRecordSoon: "玩家聊天将在游戏服务器下次启动后开始记录。",
    chatRecordDone: "完成：玩家聊天现在已经在记录了。", chatRecordLater: "已保存：没有响应控制台的世界服务器会在下次启动后开始记录。", chatTo: n => "对 " + n, chatNoWhispers: "玩家的密语不会显示在这一页。",
    chatKinds: { say: "说", yell: "喊", whisper: "密语", party: "小队", guild: "公会", channel: "频道", offscreen: "表情", other: "其它" },
    logsTitle: "服务器日志", logsHelp: "服务器某一份日志的末尾，最新的一行在最下面。", logsSearch: "筛选日志行",
    logsBad: "只看错误与警告", logsAuto: "每 15 秒自动刷新", logsLines: n => n + " 行", logsNone: "没有内容。",
    logsNoFile: "服务器还没有写过任何日志。", logsRead: "读取", size: n => n < 1048576 ? Math.max(1, Math.round(n / 1024)) + " KB" : (n / 1048576).toFixed(1) + " MB" },
  //End By leewheel
};
const ZW = () => ZONE_WORDS[lang] || ZONE_WORDS.en;
const LIVECHAT = { kind: "", q: "", players: false, lines: null, whispers: true, key: "", asked: 0, timer: null };
const LOGS = { file: "", q: "", bad: false, auto: true, limit: 300, data: null, asked: 0, timer: null };

function zone(id, page) {
  let host = document.getElementById(id);
  const main = document.querySelector('.page[data-page="' + page + '"]');
  if (!host && main) {
    host = document.createElement("div");
    host.id = id;
    main.append(host);
  }
  return host;
}

function showZones() {
  const chat = zone("liveChatZone", "gm"), logs = zone("logsZone", "vivant");
  // On the shared page (access.js's ME), only for the levels that may read them: a visitor sees the sign-in banner alone.
  const level = typeof ME === "object" && ME ? ME.level || 0 : 3;
  const chatOn = typeof VIEW === "string" && VIEW === "livechat" && level >= 1, logsOn = typeof VIEW === "string" && VIEW === "control" && level >= 3;
  clearInterval(LIVECHAT.timer);
  clearInterval(LOGS.timer);
  if (chat) { chat.hidden = !chatOn; if (chatOn) { drawLiveChat(); loadLiveChat(); LIVECHAT.timer = setInterval(() => { if (!document.hidden) loadLiveChat(); }, 5000); } }
  if (logs) { logs.hidden = !logsOn; if (logsOn) { drawLogs(); loadLogs(); LOGS.timer = setInterval(() => { if (!document.hidden && LOGS.auto) loadLogs(); }, 15000); } }
}

function drawLiveChat() {
  const host = document.getElementById("liveChatZone"), words = ZW();
  if (!host) return;
  const kinds = [["", words.chatAll], ["say,yell", words.chatSay]].concat(LIVECHAT.whispers ? [["whisper", words.chatWhisper]] : [], [["channel,party,guild", words.chatChannels]]);
  host.innerHTML = '<section class="card livechat"><h2>' + esc(words.chatTitle) + ' <span class="sub">' + esc(words.chatHelp) + "</span></h2>" +
    '<div class="toolbar"><div class="tabs" role="tablist">' + kinds.map(([kind, text]) => '<button role="tab" type="button" data-livechat-kind="' + kind + '" aria-selected="' +
      (kind === LIVECHAT.kind) + '">' + esc(text) + "</button>").join("") + "</div>" +
    '<input id="liveChatQ" type="search" autocomplete="off" placeholder="' + esc(words.chatSearch) + '" aria-label="' + esc(words.chatSearch) + '" value="' + esc(LIVECHAT.q) + '">' +
    '<label class="check" title="' + esc(words.chatPlayersHelp) + '"><input type="checkbox" id="liveChatPlayers"' + (LIVECHAT.players ? " checked" : "") + "> " + esc(words.chatPlayers) + "</label></div>" +
    '<p class="meta" id="liveChatWhispers" hidden>' + esc(words.chatNoWhispers) + '</p><div id="liveChatRecord"></div><div class="feed" id="liveChatLines"></div></section>';
  drawLiveChatLines();
}

function drawLiveChatLines() {
  const host = document.getElementById("liveChatLines"), words = ZW();
  if (!host) return;
  document.getElementById("liveChatWhispers").hidden = LIVECHAT.whispers;
  drawChatRecord();
  if (!LIVECHAT.lines) { host.innerHTML = typeof loadingHtml === "function" ? loadingHtml() : ""; return; }
  if (LIVECHAT.lines.error) { host.innerHTML = '<p class="banner">' + esc(serverSays(LIVECHAT.lines.error)) + "</p>"; return; }
  if (!LIVECHAT.lines.length) {
    const why = LIVECHAT.players && !LIVECHAT.kind && !LIVECHAT.q ? words.chatNoPlayers : LIVECHAT.kind || LIVECHAT.q || LIVECHAT.players ? words.chatQuiet : words.chatNone;
    host.innerHTML = '<p class="empty">' + esc(why) + "</p>";
    return;
  }
  host.innerHTML = "<table><tbody>" + LIVECHAT.lines.map(line => '<tr class="chat-' + esc(line.kind) + '">' +
    '<td class="meta num feed-time" title="' + esc(line.at || "") + '">' + esc(line.at ? line.at.slice(11, 19) : "") + "</td>" +
    '<td class="feed-who"><span class="name">' + esc(line.speaker) + "</span></td>" +
    '<td class="feed-kind">' + esc(line.channel || words.chatKinds[line.kind] || line.kind) + "</td>" +
    '<td class="feed-text">' + (line.target ? '<span class="meta">' + esc(words.chatTo(line.target)) + "</span> " : "") + esc(line.text) + "</td></tr>").join("") + "</tbody></table>";
}

// The players' chat is written only once the server's config says so: this PC's page offers the button, the shared
// page only says it (the files are on the server PC).
function drawChatRecord() {
  const host = document.getElementById("liveChatRecord"), words = ZW(), state = LIVECHAT.record;
  if (!host) return;
  if (!state || (state.recorded && state.next)) { host.innerHTML = LIVECHAT.recordSaid ? '<p class="meta">' + esc(LIVECHAT.recordSaid) + "</p>" : ""; return; }
  const local = typeof ME === "undefined";
  const text = state.next ? words.chatRecordSoon : local ? words.chatRecordOff : words.chatRecordOffShared;
  host.innerHTML = '<p class="banner">' + esc(text) + (local && !state.next ? ' <button type="button" id="liveChatRecordGo">' + esc(words.chatRecordGo) + "</button>" : "") +
    (LIVECHAT.recordSaid ? ' <span class="meta">' + esc(LIVECHAT.recordSaid) + "</span>" : "") + "</p>";
}

async function recordPlayersChat(button) {
  const words = ZW();
  button.disabled = true;
  let answer;
  try {
    const reply = await fetch("/api/chatlog", { method: "POST", headers: { "Content-Type": "application/json" }, body: "{}" });
    answer = await reply.json();
  } catch (error) { answer = { error: String(error) }; }
  if (answer.error) LIVECHAT.recordSaid = serverSays(answer.error);
  else {
    LIVECHAT.record = answer.playersChat || LIVECHAT.record;
    LIVECHAT.recordSaid = answer.later && answer.later.length ? words.chatRecordLater : words.chatRecordDone;
  }
  drawChatRecord();
  loadLiveChat();
}

document.addEventListener("click", event => {
  const button = event.target.closest("#liveChatRecordGo");
  if (button) recordPlayersChat(button);
});

async function loadLiveChat() {
  const asked = ++LIVECHAT.asked;
  const params = new URLSearchParams({ limit: "150" });
  if (LIVECHAT.kind) params.set("kind", LIVECHAT.kind);
  if (LIVECHAT.q) params.set("q", LIVECHAT.q);
  if (LIVECHAT.players) params.set("players", "1");
  let answer;
  try {
    const reply = await fetch("/api/chat?" + params, { cache: "no-store" });
    answer = await reply.json();
  } catch (error) { answer = { error: String(error) }; }
  if (asked !== LIVECHAT.asked) return;
  if ("playersChat" in answer && JSON.stringify(answer.playersChat) !== JSON.stringify(LIVECHAT.record)) { LIVECHAT.record = answer.playersChat; drawChatRecord(); }
  const whispers = answer.whispers !== false;
  if (whispers !== LIVECHAT.whispers) { LIVECHAT.whispers = whispers; if (!whispers && LIVECHAT.kind === "whisper") LIVECHAT.kind = ""; drawLiveChat(); }
  const lines = Array.isArray(answer.lines) ? answer.lines : { error: answer.error || "?" };
  const key = JSON.stringify(lines);
  if (key === LIVECHAT.key && LIVECHAT.lines) return;
  LIVECHAT.key = key;
  LIVECHAT.lines = lines;
  drawLiveChatLines();
}

function drawLogs() {
  const host = document.getElementById("logsZone"), words = ZW();
  if (!host) return;
  const data = LOGS.data || {}, files = data.files || [];
  const pick = '<select id="logsFile" aria-label="' + esc(words.logsTitle) + '">' + files.map(f => '<option value="' + esc(f.name) + '"' + (f.name === (data.file || LOGS.file) ? " selected" : "") + ">" +
    esc(f.name + " · " + words.size(f.size) + " · " + ago(f.at)) + "</option>").join("") + "</select>";
  const lines = '<select id="logsLimit">' + [100, 300, 1000].map(n => '<option value="' + n + '"' + (n === LOGS.limit ? " selected" : "") + ">" + esc(words.logsLines(n)) + "</option>").join("") + "</select>";
  host.innerHTML = '<section class="card logs-zone"><h2>' + esc(words.logsTitle) + ' <span class="sub">' + esc(words.logsHelp) + "</span></h2>" +
    '<div class="toolbar">' + pick + lines + '<input id="logsQ" type="search" autocomplete="off" placeholder="' + esc(words.logsSearch) + '" aria-label="' + esc(words.logsSearch) + '" value="' + esc(LOGS.q) + '">' +
    '<label class="check"><input type="checkbox" id="logsBad"' + (LOGS.bad ? " checked" : "") + "> " + esc(words.logsBad) + "</label>" +
    '<label class="check"><input type="checkbox" id="logsAuto"' + (LOGS.auto ? " checked" : "") + "> " + esc(words.logsAuto) + "</label></div>" +
    '<pre class="livelog logs-lines" id="logsLines"></pre></section>';
  drawLogLines();
}

function drawLogLines() {
  const pre = document.getElementById("logsLines"), words = ZW();
  if (!pre) return;
  const data = LOGS.data;
  if (!data) { pre.innerHTML = typeof loadingHtml === "function" ? loadingHtml() : ""; return; }
  if (data.error && !(data.lines || []).length) { pre.textContent = serverSays(data.error); return; }
  if (!(data.files || []).length) { pre.textContent = words.logsNoFile; return; }
  const lines = (data.lines || []).slice().reverse();
  pre.innerHTML = lines.length ? lines.map(l => /error|fail|crash|assert|exception/i.test(l) ? '<span class="log-bad">' + esc(l) + "</span>"
    : /warn/i.test(l) ? '<span class="log-warn">' + esc(l) + "</span>" : esc(l)).join("\n") : esc(words.logsNone);
  pre.scrollTop = pre.scrollHeight;
}

async function loadLogs() {
  const asked = ++LOGS.asked;
  const params = new URLSearchParams({ limit: String(LOGS.limit) });
  if (LOGS.file) params.set("file", LOGS.file);
  if (LOGS.q) params.set("q", LOGS.q);
  if (LOGS.bad) params.set("only", "bad");
  let answer;
  try {
    const reply = await fetch("/api/serverlogs?" + params, { cache: "no-store" });
    answer = await reply.json();
  } catch (error) { answer = { error: String(error) }; }
  if (asked !== LOGS.asked) return;
  const before = JSON.stringify((LOGS.data || {}).files || []);
  LOGS.data = answer;
  if (answer.file) LOGS.file = answer.file;
  if (before !== JSON.stringify(answer.files || [])) {           // a new size or a new file: the list again, the typing kept
    const typing = document.activeElement && document.activeElement.id === "logsQ";
    drawLogs();
    if (typing) { const q = document.getElementById("logsQ"); q.focus(); q.setSelectionRange(q.value.length, q.value.length); }
  } else drawLogLines();
}

let zoneTyping = null;
document.addEventListener("click", event => {
  const kind = event.target.closest("[data-livechat-kind]");
  if (!kind) return;
  LIVECHAT.kind = kind.dataset.livechatKind;
  LIVECHAT.lines = null;
  drawLiveChat();
  loadLiveChat();
});
document.addEventListener("input", event => {
  const id = event.target.id;
  if (id !== "liveChatQ" && id !== "logsQ") return;
  clearTimeout(zoneTyping);
  zoneTyping = setTimeout(() => {
    if (id === "liveChatQ") { LIVECHAT.q = event.target.value.trim(); loadLiveChat(); }
    else { LOGS.q = event.target.value.trim(); loadLogs(); }
  }, 300);
});
document.addEventListener("change", event => {
  const id = event.target.id;
  if (id === "liveChatPlayers") { LIVECHAT.players = event.target.checked; LIVECHAT.lines = null; drawLiveChatLines(); loadLiveChat(); }
  if (id === "logsFile") { LOGS.file = event.target.value; LOGS.data = Object.assign({}, LOGS.data, { lines: null }); loadLogs(); }
  if (id === "logsLimit") { LOGS.limit = Number(event.target.value); loadLogs(); }
  if (id === "logsBad") { LOGS.bad = event.target.checked; loadLogs(); }
  if (id === "logsAuto") LOGS.auto = event.target.checked;
});

/* ------------------------------------------------------------- page switch ---- */
let healthTimer = null;
function showServerPage(page) {
  clearInterval(perfTimer);
  clearInterval(healthTimer);
  if (page === "gm" && VIEW === "control") { loadPerf(); healthTimer = setInterval(() => { if (!document.hidden) loadPerf(); }, 30000); }
  showZones();
  if (page === "server") { loadPerf(); perfTimer = setInterval(() => { if (!document.hidden) loadPerf(); }, 30000); }
  if (page === "market") loadMarket();
  if (page === "gm") { gmShowView(); loadGm(); perfTimer = setInterval(() => { if (!document.hidden && !gmBusy()) loadGm(true); }, 10000); }
}

document.getElementById("langButton").addEventListener("click", () => {
  if (PAGE === "server" || VIEW === "control") renderPerf();
  if (PAGE === "market" || VIEW === "economy") renderMarket();
  if (PAGE === "gm") renderGm();
  showZones();
});
showServerPage(VIEW === "economy" ? "market" : PAGE);
