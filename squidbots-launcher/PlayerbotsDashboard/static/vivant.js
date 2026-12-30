/* The living world (CoA Bots 3.0): what the bots do, from the files SquidBot writes. Read only.
   The local page asks the dashboard (webapp/vivant.py); the public copy reads vivant.json beside stats.json, the same
   figures without the live log, the events journal, error texts or names that may be real players'. Uses SW, coins,
   ago and getJson of the server pages' script, which the public copy carries for this page alone. */

const VIVANT_WORDS = {
  en: {
    tabs: { population: "Population", monde: "World life", economy: "Economy", enchanters: "Enchanters", equipment: "Equipment", groups: "Groups & dungeons", loot: "General loot", health: "Health & journal" },
    journal: "Journal", details: "Details", settingsLike: "Souls and surnames (settings of the realm)",
    lootAll: "All", lootWhere: { dungeon: "Dungeons", raid: "Raids", world: "World" }, lootMin: { 4: "Epic and better", 3: "Rare and better", 2: "Uncommon and better" },
    lootWorld: "world", spreadOnStats: "The bots online by level are on the Rankings page.",
    spreadTitle: "Bots by level, day by day", spreadHelp: "The bots that have played at least once, online or not. One point a day, 90 days kept.",
    spreadGroups: { to19: "Levels 1-19", to39: "Levels 20-39", to59: "Levels 40-59", cap: "Level 60" }, spreadMerged: "Levels 41-60", spreadOld: { to19: "Levels 1-20", to39: "Levels 21-40" },
    spreadWeek: (n, days) => (n > 0 ? "+" : "") + num(n) + " in " + days + (days === 1 ? " day" : " days"), spreadShare: p => p + " %",
    spreadLow: p => "Only " + p + " % of them are below level 20: a new player meets few bots of their level.",
    spreadSplit: day => "Before " + day + " the survey did not tell level 60 apart, and its bands were one level higher (1-20, 21-40, 41-60).",
    capitalsTitle: "Capitals, last hour", capFloor: "Freed from the floor", capStill: "Standing still, moved", capCapped: "Over the hour's cap",
    capNoArrival: "No checked arrival", capZones: "Found in capitals", capOff: "City unstick is off: counted, not moved.", /* private:start */capNone: "No city squares line in CoaBots.log yet (once an hour).",/* private:end */
    buysTitle: "Auction-house buys: upgrades and bags", /* private:start */buysNone: "No buy noted yet: the bots write them with AiPlayerbot.CoaEconomy.BotAuctions.BuyLog = 1 (CoA Bots 3.2).",/* private:end */
    buysKinds: { classic: "Classic bots", selfFound: "Self-found bots" }, buysVisits: "Visits", buysUpgrades: "Upgrades", buysBags: "Bags", buysSpent: "Spent",
    buysWhy: (b, n) => b + " without budget, " + n + " with nothing worth it", buysLast: "Last buys", buysUpgrade: "upgrade", buysBag: "bag",
    buysGain: g => "gain " + g, buysLevel: l => "level " + l,
    ench: { top: s => "Top enchanters · " + s, horde: "Horde", alliance: "Alliance", count: n => n + " enchanters", skill: "Skill", orders: "Orders",
      fees: "Gold", rare: "Rare", none: "No enchanter on this side yet.", ordersWait: "Orders served and gold earned come with CoA Bots 3.3.1 (CoA Economy's order journal).",
      feed: "Rare formulas learned", feedHelp: "Formulas no trainer teaches: found in bags, bought, or the daily draw. The 20 newest.",
      feedWait: "The formulas learned come with CoA Bots 3.3.1 (CoA Economy's formula journal).", feedNone: "No rare formula learned yet.",
      how: { bags: "from its bags", drawn: "daily draw", auction: "Auction House (AH)", vendor: "vendor", need: "need roll" },
      formulas: n => n + " formulas no trainer teaches", feedMin: { 0: "Every quality", 3: "Blue and better" }, wait: "Waiting for the first reading of the realm's enchanters.", error: "The enchanters could not be read" },
    enchTitle: "Enchanters, last hour", enchOnline: "Online", enchTries: "Tries", enchPut: "Enchantments put on", enchDe: "Items disenchanted",
    enchWhy: "Nothing put on: ", /* private:start */enchNone: "No enchanters line in CoaBots.log yet (once an hour).",/* private:end */
    enchReasons: { noRecipe: "no recipe", noRod: "no rod", noReagent: "no reagent", noGold: "no gold", noGain: "no gain" },
    bgPlayed: "Battlegrounds today", botsGold: "Bots' gold",
    hourlyAt: t => "line of " + t,
    gearTitle: "How the random bots are geared, by level band", gearBots: "Bots surveyed (played at least once, online or not)", gearIlvl: "Average item level worn", gearEmpty: "Empty slots",
    gearSelf: "Made by the bot itself", gearOther: "Made by another", gearAt: t => "surveyed " + t + " ago, once an hour",
    gearHead: ["Levels", "Bots", "Avg level", "Avg item level", "Empty slots", "Quality of the items worn", "Self-made", "By another", "Enchanted"],
    gearEnch: "Enchanted pieces",
    gearFirst: "First survey under way: the figures come within a minute.", gearNone: "No random bot found in the database.",
    gearFail: e => "The survey failed: " + e, gearCurve: "Day by day, by band of levels", gearCurveWait: "One point a day: the curve starts on the second day.",
    gearMetric: { ilvl: "Average item level", empty: "Empty slots %", ench: "Enchanted pieces %" },
    goldDays: "Bots' gold, day by day (30 days)", bgDays: "Battlegrounds played, day by day (30 days, the simulated ones aside)",
    levelDays: "Levels of the bots that have played, day by day (30 days)",
    gearNote: "Bots that have played at least once. Empty slots: of the 16 a bot is expected to fill (not the shirt, the off hand or the tabard). Self-made: items whose creator is the bot (CoA Bots' artisans sign what they make).",
    qualityNames: ["Poor", "Common", "Uncommon", "Rare", "Epic", "Legendary", "Artifact", "Heirloom"],
    allKinds: "All", noEvent: "Nothing in the journal yet.", eventsHelp: "The newest 10 lines of the world's journal, written by the server as things happen (counts over the newest 200).",
    kind: { invasion: "Invasion", rush: "Rush", server_first: "Server first", guild: "Guild", stuck: "Stuck", unstuck: "Unstuck", boss: "Boss", wipe: "Wipe", order: "Order", error: "Error" },
    demo: t => "Made-up figures for " + t + ": the server does not write these files yet (CoA Bots 3.0).",
    stale: t => "Not updated for a while: " + t + ". The module has stopped writing, or the realm is down.",
    online: "Bots online", players: "Players", inCapitals: "In capitals", busy: "In a dungeon", stuck: "Stuck", zonesUsed: "Zones with bots", inBg: "In battlegrounds and arenas", pvpAll: n => n + " in PvP in all",
    demoTab: "Made-up figures: nothing on this tab comes from the server yet.",
    leveling: "XP catch-up", catchOn: "Catch-up on", /* private:start */catchOff: "Catch-up off (AiPlayerbot.CoaFreshStart.CatchUp.Enable = 0): the bots level at the normal pace.",/* private:end */
    frontIs: (lv, n) => "Players' front: level " + lv + " (median of " + n + (n === "1" ? " active player)" : " active players)"), noFront: n => "No players' front: " + n + " active players, too few to set one.",
    surveyed: t => "counted " + t + " ago, every 10 minutes", byLevel: "Random bots by level (online or not)", pcts: (a, b, c) => "1 bot in 10 is level " + a + (a > 1 ? " or below" : "") + ", half are level " + b + (b > 1 ? " or below" : "") + ", 9 in 10 are level " + c + (c > 1 ? " or below" : ""),
    pctName: { p10: "1 bot in 10 at this level or below", p50: "half of the bots at this level or below", p90: "9 bots in 10 at this level or below" },
    hourlyTitle: "Bots' levels (those that never played too) and players' front, hour by hour", front: "Players' front", hourlyWait: "One point an hour: the curve starts after the second hour.",
    raid: "Capital raid", raidPhase: { gathering: "gathering", assault: "assault" }, raidLine: (a, d) => a + " attackers · " + d + " defenders",
    king: n => "leader at " + n + " % health", stepOf: (a, b) => "step " + a + "/" + b, assaultAt: "assault",
    realNow: "Real groups in instances", simNow: "Simulated dungeons", bgNow: "Battlegrounds and arenas", bgSimOff: "Simulated battlegrounds: off.", bgSimTitle: "Simulated",
    noRealBg: "Nobody in a battleground or an arena right now.", lastReal: "Last real runs", lastSim: "Last simulated runs",
    lootTitle: "Loot: the bots' latest finds", lootSim: "simulated", lootLevel: (c, l) => c + " · level " + l,
    fate: { looted: "in the bag", equipped: "worn", unworn: "unworn", listed: "at the auction house", sold: "sold", expired: "auction expired",
      vendor: "sold to a vendor", disenchanted: "disenchanted", destroyed: "destroyed", unknown: "unknown" },
    fateBy: { player: "to a player", bot: "to a bot", ahbot: "to the AH bot" },
    fateHelp: "What became of it (CoA Economy): unknown when the item left the paths that are followed (a trade, a mail…).",
    fateSummary: "What became of the items followed (bound when equipped, last 30 days)", fateRare: "Rares", fateEpic: "Epics",
    fateLegend: "sold, sold to a vendor: gold received · at the auction house, auction expired: asking price",
    /* private:start */lootOff: "No loot journal: the game server writes no BotLoot.log yet (Logger.playerbots.loot in worldserver.conf).",/* private:end */
    lootNone: "Nothing for this filter in the journal yet. Dungeons and raids are told apart only by a bot module that writes where an item dropped.",
    lootDemo: "Made-up loot: the journal is not there.",
    dcRuns: "Dungeon Clear runs (detail)", parts: n => n + " dc on in a row", leader: "led by", noRealRun: "No real run since the server start.", noSim: "No simulated dungeon right now.", noBg: "No simulated battleground right now.",
    /* private:start */simOff: "Simulated dungeons are off: AiPlayerbot.CoaWorld.DungeonSim.Enable = 1 in playerbots.conf.",/* private:end */
    phase: { gathering: "gathering", inside: "inside", back: "coming back", playing: "playing" }, faction: { alliance: "Alliance", horde: "Horde" },
    realSim: (a, b) => a + " real · " + b + " simulated", realOnly: "real groups", clearOf: n => "of " + n + (n > 1 ? " runs" : " run") + " the game can judge", clearNone: "these dungeons do not say it", clearHelp: "Cleared: the last boss is down. A dash: the game cannot say, as for a group that walked in and finished only some of the wings, or when bosses were already dead as its run began.", sinceAt: t => "since " + t, simItems: n => n + " items looted by simulated runs today",
    raidsTitle: "Evening raids this week", /* private:start */raidsNone: "No evening raid yet this week (CoA Bots 3.6.0: AiPlayerbot.CoaWorld.RaidSim).",/* private:end */
    raidLast: d => "last evening " + d, raidTonight: "tonight", runs60: (a, b, c) => "Level 60 bots today: " + a + " with 1 simulated run · " + b + " with 2 · " + c + " with 3 or more",
    bgBought: (p, shop) => "Honor gear bought today: " + p + " after a simulated battleground" + (shop === null ? "" : ", " + shop + " in the honor rounds (real battlegrounds)"),
    bgToday: (m, a, h, hon) => "Today: " + m + " matches, Alliance " + a + " · Horde " + h + " wins, " + hon + " honor", won: side => side + " won", honor: "honor",
    everyone: "Everyone online", allChars: "Characters online", whoCols: ["Players", "Alts", "Bots", "All"], split: (p, a, b) => p + " players · " + a + " alts · " + b + " bots",
    place: { arena: "Arena", battleground: "Battleground", raid: "Raid", dungeon: "Dungeon", capital: "Capital", world: "Out in the world" },
    raidPart: n => "of which " + n + " in a raid", everyoneHelp: "Players, their alts and party bots, and the random bots; each one counted once, in the first place that fits: arena, battleground, raid, dungeon, capital, world.", soon: "comes with CoA Bots 3.0", /* private:start */perfOff: "PerfMon is off on this realm: no cost by strategy. Turn it on with .playerbots pmon toggle (game master, in game or at the world console), or AiPlayerbot.PerfMonEnabled = 1 in playerbots.conf.",/* private:end */
    waiting: what => "Waiting for the first survey (" + what + "): the server writes it once this page asks, usually within two minutes.",
    /* private:start */missing: "No %s from this realm: turn on %s = 1 in playerbots.conf (with AiPlayerbot.CoaDataFiles = 1), then restart the realm.",/* private:end */
    noDataYet: "No data yet: real and simulated dungeon groups come with CoA Bots 3.0 (CoA SquidBot, CoA World, Dungeon Clear).",
    /* private:start */files: { world: "population and health file (world.json)", economy: "economy file (economy.json)", monde: "world life file (monde.json)", events: "journal (events.jsonl)" },/* private:end */
    zones: "Where they are", capital: "capital", activities: "What they do", souls: "Souls", surnames: "Surnames", soonL1: "comes with CoA Bots 3.0 (L1)", /* private:start */soulsOff: "Souls are off on this realm (AiPlayerbot.CoaSoul.Enable = 0).",/* private:end */
    surnameMode: ["None", "“Bot”", "From the list"], surnameHelp: ["Bots show their first name only.", "Every bot is named “First Bot” (as in 2.x).", n => "A family name per bot, drawn once from a list of " + n + "."],
    mostWorn: "Most worn",
    act: { quest: "Questing", grind: "Grinding", camp: "Camping", city: "In town", travel: "Travelling", flight: "Flying", wander_random: "Wandering", wander_npc: "Visiting NPCs",
      rest: "Resting", fish: "Fishing", gather: "Gathering", pvp: "PvP", dungeon: "Dungeon (simulated)", idle: "Idle" },
    actFamily: { quest: "Questing", fight: "Fighting (grind, camp, PvP, dungeon)", town: "In town", move: "On the move (travel, flight, wandering, NPCs)",
      craft: "Gathering and fishing", rest: "Resting or idle" }, actDetail: "The 14 activities",
    capitals: "Capitals", alliance: "Alliance", horde: "Horde", noCapital: "No bot in a capital right now.",
    invasionsNow: "Invasions", rushesNow: "Rushes", guilds: "Guilds", guildsTop: "the 15 with the most members", guildOrders: "Guild orders", stuck24: "Bots stuck at some point, 24 h", unstuck24: "Freed, 24 h",
    happening: "Happening now", nothingNow: "No invasion or rush right now.", ends: "ends", members: "Members", onlineCol: "All online", bank: "Bank", openOrders: "Open orders",
    noGuild: "No guild yet.", noGuildOrder: "No guild order.", firsts: "Server firsts", noFirst: "No server first yet.", highlights: "Latest highlights",
    noHighlight: "Nothing yet in the journal.", fromEvents: "counted in the world's journal", guildOrderState: { shared: "shared from the bank", crafted: "crafted", bought: "bought", none: "not served", open: "open", done: "done" },
    botsOnline: "Bots online", announced: "announced", starts: "starts", wave: "wave", nodes: "nodes", level: "level", servedBy: "by", sinceStart: "since the server start",
    smelt: "Smelting, 24 h", disenchant: "Disenchanting and prospecting, 24 h", fromItems: n => "from " + n + " items", fromOre: n => "prospected from " + n + " ore", resumed: "Auctions shifted at start-up", clock: "Auction clock",
    clockOn: "Auctions run on game time: the hours the server is off are added to every auction.", clockOff: "Auctions run on real time (clock off).",
    offlineAdded: "Added at the last start", expired: "Expired, 24 h", soldClock: "Sold, 24 h", relisted: "Relisted, 24 h",
    ahbot: "Auction house bot, 24 h", listed: "Listed", bought: "Bought", goldIn: "Gold in", goldOut: "Gold out",
    ramping: "Ramping up", rampFoot: (o, t) => o + " / " + t + " bots in, tick counted 5 min after 95 %", rampLeft: m => "tick counted in " + m + " min",
    maxSinceStart: "max since the server start", stuckSince: t => "Bots stuck at some point since " + t, unstuckSince: t => "Freed since " + t, detections: n => n + " detections",
    stuckEvents: "From the journal (stuck and freed)", liveLog: "Live log", /* private:start */logHelp: "The newest lines of CoaBots.log, read again every 15 s.",/* private:end */ logFilter: "Filter",
    /* private:start */noLog: "No CoaBots.log for this realm.",/* private:end */ noMatch: "No line matches.",
    soul: { lazy: "Lazy", quester: "Quester", wanderer: "Wanderer", trader: "Trader", pvp: "PvP" },
    auctions: "Auctions", goldAll: "Gold in circulation", goldBots: "Held by bots", sold24: "Sold, 24 h", crafted24: "Crafted, 24 h", ordersTile: "Orders (last 50)", refusedN: n => n + " refused", goldWait: "first count within 10 min", needs: what => "Nothing yet: needs " + what + " in the module settings.", nothing24: "Nothing yet in the last 24 h.", noAuction: "No auction right now.",
    categories: "Prices by category", cat: "Category", avg: "Average", band: "Low · usual · high", volume: "Sold 24 h",
    topSales: "Best sellers, 24 h", crafts: "Crafts, 24 h", orders: "Orders to crafting bots", item: "Item", qty: "Qty", gold: "Gold",
    orderState: { mailed: "mailed", refused: "refused", busy: "busy" },
    by: "by", forWhom: "for", profit: "profit", auctionsWeek: "Auctions, 48 h",
    runsToday: "Runs today", cleared: "Cleared", wipes: "Wipes", bossKills: "Bosses killed", running: "Running now",
    noRun: "No group in a dungeon right now.", dungeon: "Dungeon", runs: "Runs", median: "Median", best: "Best", started: "started",
    bosses: "bosses", lastRuns: "Last runs", result: { clear: "cleared", wipe: "wiped", aborted: "aborted", setup_failed: "failed to start", left: "left", ended: "end unknown" }, difficulty: ["", "heroic", "mythic"], perDungeon: "Today, by dungeon", dayHead: "Today:", dayRuns: (t, n) => t + (n > 1 ? " dungeons run" : " dungeon run"), dayRaid: r => r + " raided", dayBg: (t, n) => t + (n > 1 ? " battlegrounds" : " battleground"),
    dayTop: (t, n) => t + (n > 1 ? " more bots at level 60" : " more bot at level 60"),
    peopleProtected: n => n + " protected, never replaced (linked to a player, for instance)", arenaNow: (n, p) => "In an arena right now: " + n + (n === "1" ? " bot, " : " bots, ") + p + " % of those online.",
    arenaGoal: (p, m) => p !== "0" ? "Bots that play arenas, in a match or waiting for one: the server aims at " + p + " % of the bots" + (m ? ", at most " + m + " % of the level 60 ones online." : ".") : "Target: 0 %, no 2v2 or 3v3 match between bots; bot teams still play against players.",
    peopleRecycled: (n, d) => n + " grown to 60 and replaced, " + d + " today", bossSkipped: n => n + (n === 1 ? " boss skipped" : " bosses skipped"), skippedWhy: { unreachable: "out of reach", player: "a player asked" }, raidGroups: (a, h) => "groups: " + a + " · " + h, raidNights: d => "went: " + d, raidDays: (d, h) => "planned: " + d + h, raidDaily: "every evening",
    bgBracket: "BG bracket", countedAgo: t => "counted " + t + " ago", people: "New blood", peopleOn: "Online", peopleOff: "In reserve", peopleMade: (n, d) => n + " characters started again at level 1 since the beginning" + (d === null ? "" : ", " + d + " in the last day"),
    byBand: (real, sim) => "Today's dungeons by level band (the group's average level): " + real + " real, " + sim + " simulated", band: "Levels",
    tick: "World tick", tickFoot: (p, m) => (p === null ? "" : "95 % under " + p + " ms · ") + (m === null ? "" : "max " + m + " ms"), botsCpu: "Bots per tick", botsCpuFoot: p => "95 % of the time under " + p + " ms", /* private:start */perfNone: "not measured (PerfMon is off)",/* private:end */
    build: "Time to write this page's figures", buildFoot: "taken from the game each time, all files together", strategies: "Cost by strategy, microseconds per tick",
    stuckList: "Stuck bots", noStuck: "No bot is stuck.", since: "since", tickChart: "Tick (ms), 6 h", botsChart: "Bots online, 6 h", curveWait: "The curve draws itself as readings come in: a point every 5 minutes while this page is open.",
    actionsSoon: "Commands to the bots (stop, resume, summon, unstuck) arrive with the module, through the world console.",
  },
  fr: {
    tabs: { population: "Population", monde: "Vie du monde", economy: "Économie", enchanters: "Enchanteurs", equipment: "Équipement", groups: "Groupes et donjons", loot: "Butin général", health: "Santé et journal" },
    journal: "Journal", details: "Détails", settingsLike: "Âmes et noms de famille (réglages du royaume)",
    lootAll: "Tout", lootWhere: { dungeon: "Donjons", raid: "Raids", world: "Monde" }, lootMin: { 4: "Épique et mieux", 3: "Rare et mieux", 2: "Inhabituel et mieux" },
    lootWorld: "monde", spreadOnStats: "Les bots en ligne par niveau sont sur la page Classements.",
    spreadTitle: "Bots par niveau, jour par jour", spreadHelp: "Les bots qui ont joué au moins une fois, en ligne ou non. Un point par jour, gardé 90 jours.",
    spreadGroups: { to19: "Niveaux 1-19", to39: "Niveaux 20-39", to59: "Niveaux 40-59", cap: "Niveau 60" }, spreadMerged: "Niveaux 41-60", spreadOld: { to19: "Niveaux 1-20", to39: "Niveaux 21-40" },
    spreadWeek: (n, days) => (n > 0 ? "+" : "") + num(n) + " en " + days + (days === 1 ? " jour" : " jours"), spreadShare: p => String(p).replace(".", ",") + " %",
    spreadLow: p => "Seulement " + String(p).replace(".", ",") + " % d’entre eux sont sous le niveau 20 : un joueur qui débute croise peu de bots de son niveau.",
    spreadSplit: day => "Avant le " + day + ", le relevé ne séparait pas le niveau 60, et ses tranches montaient un niveau plus haut (1-20, 21-40, 41-60).",
    capitalsTitle: "Capitales, dernière heure", capFloor: "Sortis du sol", capStill: "Immobiles, déplacés", capCapped: "Au-delà du plafond de l’heure",
    capNoArrival: "Arrivée non vérifiée", capZones: "Trouvés en capitale", capOff: "Le déblocage en ville est coupé : compté, pas déplacé.", /* private:start */capNone: "Pas encore de ligne city squares dans CoaBots.log (une par heure).",/* private:end */
    buysTitle: "Achats à l’hôtel des ventes : améliorations et sacs", /* private:start */buysNone: "Aucun achat noté pour l’instant : les bots les écrivent avec AiPlayerbot.CoaEconomy.BotAuctions.BuyLog = 1 (CoA Bots 3.2).",/* private:end */
    buysKinds: { classic: "Bots classiques", selfFound: "Bots autonomes" }, buysVisits: "Visites", buysUpgrades: "Améliorations", buysBags: "Sacs", buysSpent: "Dépensé",
    buysWhy: (b, n) => b + " sans budget, " + n + " sans rien d’intéressant", buysLast: "Derniers achats", buysUpgrade: "amélioration", buysBag: "sac",
    buysGain: g => "gain " + g, buysLevel: l => "niveau " + l,
    ench: { top: s => "Meilleurs enchanteurs · " + s, horde: "Horde", alliance: "Alliance", count: n => n + " enchanteurs", skill: "Compétence", orders: "Commandes",
      fees: "Or", rare: "Rares", none: "Aucun enchanteur de ce côté pour l’instant.", ordersWait: "Les commandes servies et l’or gagné arrivent avec CoA Bots 3.3.1 (journal des commandes de CoA Economy).",
      feed: "Formules rares apprises", feedHelp: "Les formules qu’aucun entraîneur n’enseigne : trouvées dans les sacs, achetées ou tirées au sort chaque jour. Les 20 dernières.",
      feedWait: "Les formules apprises arrivent avec CoA Bots 3.3.1 (journal des formules de CoA Economy).", feedNone: "Aucune formule rare apprise pour l’instant.",
      how: { bags: "de ses sacs", drawn: "tirage du jour", auction: "Hôtel des ventes (HV)", vendor: "vendeur", need: "jet de besoin" },
      formulas: n => n + " formules qu’aucun entraîneur n’enseigne", feedMin: { 0: "Toutes qualités", 3: "Bleu et mieux" }, wait: "En attente de la première lecture des enchanteurs du royaume.", error: "Les enchanteurs n’ont pas pu être lus" },
    enchTitle: "Enchanteurs, dernière heure", enchOnline: "En ligne", enchTries: "Essais", enchPut: "Enchantements posés", enchDe: "Objets désenchantés",
    enchWhy: "Rien posé : ", /* private:start */enchNone: "Pas encore de ligne enchanters dans CoaBots.log (une par heure).",/* private:end */
    enchReasons: { noRecipe: "pas de recette", noRod: "pas de bâtonnet", noReagent: "pas de composant", noGold: "pas d’or", noGain: "pas de gain" },
    bgPlayed: "Champs de bataille du jour", botsGold: "Or des bots",
    hourlyAt: t => "ligne de " + t,
    gearTitle: "L’équipement des bots aléatoires, par tranche de niveaux", gearBots: "Bots relevés (ont joué au moins une fois, en ligne ou non)", gearIlvl: "Niveau d’objet moyen porté", gearEmpty: "Emplacements vides",
    gearSelf: "Fabriqué par le bot lui-même", gearOther: "Fabriqué par un autre", gearAt: t => "relevé il y a " + t + ", une fois par heure",
    gearHead: ["Niveaux", "Bots", "Niveau moyen", "Niveau d’objet moyen", "Emplacements vides", "Qualité des objets portés", "Fait soi-même", "Par un autre", "Enchantées"],
    gearEnch: "Pièces enchantées",
    gearFirst: "Premier relevé en cours : les chiffres arrivent dans la minute.", gearNone: "Aucun bot aléatoire dans la base.",
    gearFail: e => "Le relevé a échoué : " + e, gearCurve: "Jour par jour, par tranche de niveaux", gearCurveWait: "Un point par jour : la courbe commence le deuxième jour.",
    gearMetric: { ilvl: "Niveau d’objet moyen", empty: "Emplacements vides %", ench: "Pièces enchantées %" },
    goldDays: "Or des bots, jour par jour (30 jours)", bgDays: "Champs de bataille joués, jour par jour (30 jours, sans les simulés)",
    levelDays: "Niveaux des bots ayant déjà joué, jour par jour (30 jours)",
    gearNote: "Bots qui ont joué au moins une fois. Emplacements vides : parmi les 16 qu’un bot doit remplir (ni la chemise, ni la main gauche, ni le tabard). Fait soi-même : objets dont le créateur est le bot (les artisans de CoA Bots signent ce qu’ils fabriquent).",
    qualityNames: ["Médiocre", "Commun", "Inhabituel", "Rare", "Épique", "Légendaire", "Artefact", "Héritage"],
    allKinds: "Tout", noEvent: "Rien dans le journal pour l’instant.", eventsHelp: "Les 10 dernières lignes du journal du monde, écrites par le serveur au fil de l’eau (comptes sur les 200 dernières).",
    kind: { invasion: "Invasion", rush: "Ruée", server_first: "Premier du serveur", guild: "Guilde", stuck: "Coincé", unstuck: "Décoincé", boss: "Boss", wipe: "Wipe", order: "Commande", error: "Erreur" },
    demo: t => "Données factices pour " + t + " : le serveur n'écrit pas encore ces fichiers (CoA Bots 3.0).",
    stale: t => "Pas de mise à jour depuis un moment : " + t + ". Le module n'écrit plus, ou le royaume est arrêté.",
    online: "Bots en ligne", players: "Joueurs", inCapitals: "En capitale", busy: "En donjon", stuck: "Coincés", zonesUsed: "Zones occupées", inBg: "En champ de bataille ou arène", pvpAll: n => n + " en JcJ au total",
    demoTab: "Chiffres factices : rien dans cet onglet ne vient encore du serveur.",
    leveling: "Rattrapage d’XP", catchOn: "Rattrapage actif", /* private:start */catchOff: "Rattrapage coupé (AiPlayerbot.CoaFreshStart.CatchUp.Enable = 0) : les bots montent au rythme normal.",/* private:end */
    frontIs: (lv, n) => "Front des joueurs : niveau " + lv + " (médiane de " + n + (n === "1" ? " joueur actif)" : " joueurs actifs)"), noFront: n => "Pas de front des joueurs : " + n + " joueurs actifs, trop peu pour en fixer un.",
    surveyed: t => "compté il y a " + t + ", toutes les 10 minutes", byLevel: "Bots aléatoires par niveau (en ligne ou non)", pcts: (a, b, c) => "1 bot sur 10 est au niveau " + a + (a > 1 ? " ou moins" : "") + ", la moitié au niveau " + b + (b > 1 ? " ou moins" : "") + ", 9 sur 10 au niveau " + c + (c > 1 ? " ou moins" : ""),
    pctName: { p10: "1 bot sur 10 à ce niveau ou moins", p50: "la moitié des bots à ce niveau ou moins", p90: "9 bots sur 10 à ce niveau ou moins" },
    hourlyTitle: "Niveaux des bots (jamais connectés compris) et front des joueurs, heure par heure", front: "Front des joueurs", hourlyWait: "Un point par heure : la courbe commence après la deuxième heure.",
    raid: "Raid de capitale", raidPhase: { gathering: "rassemblement", assault: "assaut" }, raidLine: (a, d) => a + " attaquants · " + d + " défenseurs",
    king: n => "chef à " + n + " % de vie", stepOf: (a, b) => "étape " + a + "/" + b, assaultAt: "assaut",
    realNow: "Groupes réels en instance", simNow: "Donjons simulés", bgNow: "Champs de bataille et arènes", bgSimOff: "BG simulés : coupés.", bgSimTitle: "Simulés",
    noRealBg: "Personne en champ de bataille ou en arène en ce moment.", lastReal: "Derniers runs réels", lastSim: "Derniers runs simulés",
    lootTitle: "Butin : les dernières trouvailles des bots", lootSim: "simulé", lootLevel: (c, l) => c + " · niveau " + l,
    fate: { looted: "au sac", equipped: "porté", unworn: "retiré", listed: "à l’hôtel des ventes", sold: "vendu", expired: "enchère expirée",
      vendor: "vendu au marchand", disenchanted: "désenchanté", destroyed: "détruit", unknown: "inconnu" },
    fateBy: { player: "à un joueur", bot: "à un bot", ahbot: "au bot de l’HV" },
    fateHelp: "Ce qu’il est devenu (CoA Economy) : inconnu quand l’objet a quitté les chemins suivis (un échange, un courrier…).",
    fateSummary: "Ce que sont devenus les objets suivis (liés quand équipés, 30 derniers jours)", fateRare: "Rares", fateEpic: "Épiques",
    fateLegend: "vendu, vendu au marchand : or reçu · à l’hôtel des ventes, enchère expirée : prix demandé",
    /* private:start */lootOff: "Pas de journal du butin : le serveur de jeu n’écrit pas encore de BotLoot.log (Logger.playerbots.loot dans worldserver.conf).",/* private:end */
    lootNone: "Rien pour ce filtre dans le journal pour l’instant. Donjons et raids ne se distinguent qu’avec un module de bots qui écrit où l’objet est tombé.",
    lootDemo: "Butin factice : le journal est absent.",
    dcRuns: "Runs Dungeon Clear (détail)", parts: n => n + " dc on à la suite", leader: "mené par", noRealRun: "Aucun run réel depuis le démarrage du serveur.", noSim: "Aucun donjon simulé en ce moment.", noBg: "Aucun champ de bataille simulé en ce moment.",
    /* private:start */simOff: "Les donjons simulés sont coupés : AiPlayerbot.CoaWorld.DungeonSim.Enable = 1 dans playerbots.conf.",/* private:end */
    phase: { gathering: "rassemblement", inside: "à l’intérieur", back: "retour", playing: "en cours" }, faction: { alliance: "Alliance", horde: "Horde" },
    realSim: (a, b) => a + " réels · " + b + " simulés", realOnly: "groupes réels", clearOf: n => "sur " + n + (n > 1 ? " runs" : " run") + " que le jeu sait juger", clearNone: "ces donjons ne le disent pas", clearHelp: "Terminé : le dernier boss est tombé. Un tiret : le jeu ne peut pas le dire, par exemple pour un groupe entré à pied qui n’a fini qu’une partie des ailes, ou quand des boss étaient déjà morts au début du run.", sinceAt: t => "depuis " + t, simItems: n => n + " objets ramassés par les runs simulés aujourd’hui",
    raidsTitle: "Raids du soir de la semaine", /* private:start */raidsNone: "Pas encore de raid du soir cette semaine (CoA Bots 3.6.0 : AiPlayerbot.CoaWorld.RaidSim).",/* private:end */
    raidLast: d => "dernier soir " + d, raidTonight: "ce soir", runs60: (a, b, c) => "Bots 60 aujourd’hui : " + a + " avec 1 run simulé · " + b + " avec 2 · " + c + " avec 3 ou plus",
    bgBought: (p, shop) => "Équipement d’honneur acheté aujourd’hui : " + p + " après un BG simulé" + (shop === null ? "" : ", " + shop + " dans les rondes d’honneur (vrais BG)"),
    bgToday: (m, a, h, hon) => "Aujourd’hui : " + m + " matchs, victoires Alliance " + a + " · Horde " + h + ", " + hon + " points d’honneur", won: side => "victoire " + side, honor: "honneur",
    everyone: "Tout le monde en ligne", allChars: "Personnages en ligne", whoCols: ["Joueurs", "Alts", "Bots", "Total"], split: (p, a, b) => p + " joueurs · " + a + " alts · " + b + " bots",
    place: { arena: "Arène", battleground: "Champ de bataille", raid: "Raid", dungeon: "Donjon", capital: "Capitale", world: "Dans le monde" },
    raidPart: n => "dont " + n + " en raid", everyoneHelp: "Les joueurs, leurs alts et bots de groupe, et les bots aléatoires ; chacun compté une fois, au premier lieu qui convient : arène, champ de bataille, raid, donjon, capitale, monde.", soon: "arrive avec CoA Bots 3.0", /* private:start */perfOff: "PerfMon est coupé sur ce royaume : pas de coût par stratégie. Active-le avec .playerbots pmon toggle (maître de jeu, en jeu ou à la console du monde), ou AiPlayerbot.PerfMonEnabled = 1 dans playerbots.conf.",/* private:end */
    waiting: what => "En attente du premier relevé (" + what + ") : le serveur l’écrit quand cette page le demande, en général en moins de deux minutes.",
    /* private:start */missing: "Pas de %s sur ce royaume : active %s = 1 dans playerbots.conf (avec AiPlayerbot.CoaDataFiles = 1), puis redémarre le royaume.",/* private:end */
    noDataYet: "Pas encore de données : les groupes réels et simulés arrivent avec CoA Bots 3.0 (CoA SquidBot, CoA Monde, Dungeon Clear).",
    /* private:start */files: { world: "fichier de population et de santé (world.json)", economy: "fichier d’économie (economy.json)", monde: "fichier de vie du monde (monde.json)", events: "journal (events.jsonl)" },/* private:end */
    zones: "Où ils sont", capital: "capitale", activities: "Ce qu'ils font", souls: "Âmes", surnames: "Surnoms", soonL1: "arrive avec CoA Bots 3.0 (L1)", /* private:start */soulsOff: "Les âmes sont coupées sur ce royaume (AiPlayerbot.CoaSoul.Enable = 0).",/* private:end */
    surnameMode: ["Aucun", "« Bot »", "Liste"], surnameHelp: ["Les bots ne montrent que leur prénom.", "Chaque bot s'appelle « Prénom Bot » (comme en 2.x).", n => "Un nom de famille par bot, tiré une fois pour toutes d'une liste de " + n + "."],
    mostWorn: "Les plus portés",
    act: { quest: "En quête", grind: "Farm", camp: "Campent", city: "En ville", travel: "En voyage", flight: "En vol", wander_random: "Se promènent", wander_npc: "Chez les PNJ",
      rest: "Se reposent", fish: "Pêche", gather: "Récolte", pvp: "JcJ", dungeon: "Donjon (simulé)", idle: "Inactifs" },
    actFamily: { quest: "En quête", fight: "Au combat (farm, camp, JcJ, donjon)", town: "En ville", move: "En route (voyage, vol, promenade, PNJ)",
      craft: "Récolte et pêche", rest: "Au repos ou inactifs" }, actDetail: "Les 14 activités",
    capitals: "Capitales", alliance: "Alliance", horde: "Horde", noCapital: "Aucun bot en capitale pour l’instant.",
    invasionsNow: "Invasions", rushesNow: "Ruées", guilds: "Guildes", guildsTop: "les 15 qui ont le plus de membres", guildOrders: "Commandes de guilde", stuck24: "Bots coincés à un moment, 24 h", unstuck24: "Décoincés, 24 h",
    happening: "En ce moment", nothingNow: "Aucune invasion ni ruée en ce moment.", ends: "fin", members: "Membres", onlineCol: "Tous en ligne", bank: "Banque", openOrders: "Commandes ouvertes",
    noGuild: "Aucune guilde pour l’instant.", noGuildOrder: "Aucune commande de guilde.", firsts: "Premiers du serveur", noFirst: "Aucun premier du serveur pour l’instant.", highlights: "Derniers faits marquants",
    noHighlight: "Rien dans le journal pour l’instant.", fromEvents: "comptés dans le journal du monde", guildOrderState: { shared: "donnée par la banque", crafted: "fabriquée", bought: "achetée", none: "non servie", open: "ouverte", done: "livrée" },
    botsOnline: "Bots en ligne", announced: "annoncée", starts: "début", wave: "vague", nodes: "filons", level: "niveau", servedBy: "par", sinceStart: "depuis le démarrage du serveur",
    smelt: "Fonte, 24 h", disenchant: "Désenchantement et prospection, 24 h", fromItems: n => "de " + n + " objets", fromOre: n => "prospecté dans " + n + " minerais", resumed: "Enchères décalées au démarrage", clock: "Horloge des enchères",
    clockOn: "Les enchères tournent sur le temps de jeu : les heures où le serveur est arrêté sont ajoutées à chaque enchère.", clockOff: "Les enchères tournent sur le temps réel (horloge coupée).",
    offlineAdded: "Ajouté au dernier démarrage", expired: "Expirées, 24 h", soldClock: "Vendues, 24 h", relisted: "Remises en vente, 24 h",
    ahbot: "Bot de l’hôtel des ventes, 24 h", listed: "Mises en vente", bought: "Achats", goldIn: "Or reçu", goldOut: "Or dépensé",
    ramping: "Montée en charge", rampFoot: (o, t) => o + " / " + t + " bots connectés, tick compté 5 min après 95 %", rampLeft: m => "tick compté dans " + m + " min",
    maxSinceStart: "max depuis le démarrage", stuckSince: t => "Bots coincés à un moment depuis " + t, unstuckSince: t => "Décoincés depuis " + t, detections: n => n + " détections",
    stuckEvents: "D’après le journal (coincés et décoincés)", liveLog: "Logs en direct", /* private:start */logHelp: "Les dernières lignes de CoaBots.log, relues toutes les 15 s.",/* private:end */ logFilter: "Filtrer",
    /* private:start */noLog: "Pas de CoaBots.log pour ce royaume.",/* private:end */ noMatch: "Aucune ligne ne correspond.",
    soul: { lazy: "Paresseux", quester: "Quêteur", wanderer: "Flâneur", trader: "Commerçant", pvp: "JcJ" },
    auctions: "Enchères", goldAll: "Or en circulation", goldBots: "Détenu par les bots", sold24: "Vendus, 24 h", crafted24: "Fabriqués, 24 h", ordersTile: "Commandes (50 dernières)", refusedN: n => n + " refusée(s)", goldWait: "premier compte sous 10 min", needs: what => "Rien pour l’instant : il faut " + what + " dans les réglages du module.", nothing24: "Rien pour l’instant sur les dernières 24 h.", noAuction: "Aucune enchère pour l’instant.",
    categories: "Prix par catégorie", cat: "Catégorie", avg: "Moyen", band: "Bas · usuel · haut", volume: "Vendus 24 h",
    topSales: "Meilleures ventes, 24 h", crafts: "Artisanat, 24 h", orders: "Commandes aux bots artisans", item: "Objet", qty: "Qté", gold: "Or",
    orderState: { mailed: "envoyée", refused: "refusée", busy: "artisan occupé" },
    by: "par", forWhom: "pour", profit: "bénéfice", auctionsWeek: "Enchères, 48 h",
    runsToday: "Runs du jour", cleared: "Terminés", wipes: "Wipes", bossKills: "Boss tués", running: "En cours",
    noRun: "Aucun groupe en donjon pour l'instant.", dungeon: "Donjon", runs: "Runs", median: "Médiane", best: "Record", started: "commencé",
    bosses: "boss", lastRuns: "Derniers runs", result: { clear: "terminé", wipe: "wipe", aborted: "abandonné", setup_failed: "échec au départ", left: "quitté", ended: "fin inconnue" }, difficulty: ["", "héroïque", "mythique"], perDungeon: "Aujourd’hui, par donjon", dayHead: "Aujourd’hui :", dayRuns: (t, n) => t + (n > 1 ? " donjons faits" : " donjon fait"), dayRaid: r => r + " en raid", dayBg: (t, n) => t + (n > 1 ? " champs de bataille" : " champ de bataille"),
    dayTop: (t, n) => t + (n > 1 ? " bots de plus au niveau 60" : " bot de plus au niveau 60"),
    peopleProtected: n => n + (n === "1" ? " protégé, jamais remplacé" : " protégés, jamais remplacés") + " (lien avec un joueur, par exemple)", arenaNow: (n, p) => "Dans une arène en ce moment : " + n + (n === "1" ? " bot, soit " : " bots, soit ") + p + " % des bots en ligne.",
    arenaGoal: (p, m) => p !== "0" ? "Bots qui font de l’arène, en combat ou en attente : le serveur vise " + p + " % des bots" + (m ? ", au plus " + m + " % des niveaux 60 en ligne." : ".") : "Cible : 0 %, aucun match 2v2 ou 3v3 entre bots ; des équipes de bots jouent encore contre les joueurs.",
    peopleRecycled: (n, d) => n + " arrivés au 60 puis remplacés, dont " + d + " aujourd’hui", bossSkipped: n => n + " boss " + (n === 1 ? "sauté" : "sautés"), skippedWhy: { unreachable: "hors d’atteinte", player: "demandé par un joueur" }, raidGroups: (a, h) => "groupes : " + a + " · " + h, raidNights: d => "partis : " + d, raidDays: (d, h) => "prévu : " + d + h, raidDaily: "tous les soirs",
    bgBracket: "tranche de BG", bgNames: { "Warsong Gulch": "Goulet des Chanteguerres", "Arathi Basin": "Bassin d'Arathi", "Alterac Valley": "Vallée d'Alterac", "Eye of the Storm": "L'Œil du cyclone" },
    countedAgo: t => "compté il y a " + t, people: "Sang neuf", peopleOn: "En ligne", peopleOff: "En réserve", peopleMade: (n, d) => n + " personnages repartis du niveau 1 depuis le début" + (d === null ? "" : ", dont " + d + " sur un jour"),
    byBand: (real, sim) => "Donjons du jour par tranche de niveaux (niveau moyen du groupe) : " + real + " réels, " + sim + " simulés", band: "Niveaux",
    tick: "Tick du monde", tickFoot: (p, m) => (p === null ? "" : "95 % sous " + p + " ms · ") + (m === null ? "" : "max " + m + " ms"), botsCpu: "Bots par tick", botsCpuFoot: p => "95 % du temps sous " + p + " ms", /* private:start */perfNone: "non mesuré (PerfMon coupé)",/* private:end */
    build: "Temps d’écriture des chiffres de cette page", buildFoot: "pris au jeu à chaque fois, tous fichiers ensemble", strategies: "Coût par stratégie, microsecondes par tick",
    stuckList: "Bots coincés", noStuck: "Aucun bot coincé.", since: "depuis", tickChart: "Tick (ms), 6 h", botsChart: "Bots en ligne, 6 h", curveWait: "La courbe se dessine au fil des relevés : un point toutes les 5 minutes tant que cette page est ouverte.",
    actionsSoon: "Les commandes aux bots (arrêt, reprise, invocation, décoincer) arriveront avec le module, par la console du monde.",
  },
  zh: {
    tabs: { population: "在线概况", monde: "世界生活", economy: "经济", enchanters: "附魔师", equipment: "装备", groups: "队伍与副本", loot: "掉落总览", health: "健康与日志" },
    journal: "日志", details: "详情", settingsLike: "灵魂与姓氏（国度设置）",
    lootAll: "全部", lootWhere: { dungeon: "副本", raid: "团队副本", world: "野外" }, lootMin: { 4: "史诗及以上", 3: "稀有及以上", 2: "优秀及以上" },
    lootWorld: "野外", spreadOnStats: "按等级的分布在「统计」页。",
    capitalsTitle: "主城，最近一小时", capFloor: "从地面解脱", capStill: "原地卡住，已被移动", capCapped: "超过每小时上限",
    capNoArrival: "没有可核对的到达记录", capZones: "在主城被发现", capOff: "主城解卡已关闭：只统计，不移动。", capNone: "机器人日志文件 里还没有主城广场的记录（每小时一次）。",
    buysTitle: "拍卖行采购：升级与背包", buysNone: "还没有采购记录：机器人会在 相关设置项 = 1 时写入（CoA Bots 3.2）。",
    buysKinds: { classic: "经典机器人", selfFound: "自给自足机器人" }, buysVisits: "逛店次数", buysUpgrades: "升级件数", buysBags: "背包", buysSpent: "花费",
    buysWhy: (b, n) => b + " 没有预算，" + n + " 没有值得买的", buysLast: "最近采购", buysUpgrade: "升级", buysBag: "背包",
    buysGain: g => "提升 " + g, buysLevel: l => "等级 " + l,
    ench: { top: s => "附魔排行 · " + s, horde: "部落", alliance: "联盟", count: n => n + " 名附魔师", skill: "技能", orders: "订单",
      fees: "金币", rare: "稀有配方", none: "这一阵营还没有附魔师。", ordersWait: "已服务订单与赚到的金币需要 CoA Bots 3.3.1（CoA Economy 的订单日志）。",
      feed: "学到的稀有配方", feedHelp: "训练师不教的配方：从背包、购买或每日抽取获得。显示最新 20 条。",
      feedWait: "已学配方需要 CoA Bots 3.3.1（CoA Economy 的配方日志）。", feedNone: "还没有学到稀有配方。",
      how: { bags: "来自自己的背包", drawn: "每日抽取", auction: "拍卖行", vendor: "商人", need: "需求掷骰" },
      formulas: n => n + " 个训练师不教的配方", feedMin: { 0: "全部品质", 3: "蓝色及以上" }, wait: "正在等待本国度附魔师的第一次统计。", error: "读取附魔师失败" },
    enchTitle: "附魔师，最近一小时", enchOnline: "在线", enchTries: "尝试次数", enchPut: "成功附魔", enchDe: "分解物品",
    enchWhy: "没有附魔成功：", enchNone: "机器人日志文件 里还没有附魔师记录（每小时一次）。",
    enchReasons: { noRecipe: "没有配方", noRod: "没有附魔棒", noReagent: "没有材料", noGold: "没钱", noGain: "没有提升" },
    progress: "成长进度", maxLevel: "最高等级", maxSince: t => "自 " + t + " 起", medianLevel: "随机机器人等级中位数", dungeonsToday: "今日副本次数",
    bgPlayed: "今日战场场次", enchantsHour: "最近一小时附魔", botsGold: "机器人金币", auctionsNow: "拍卖中",
    hourlyAt: t => t + " 记录", bgStore: "需要 战场统计开关 = 1", bgUnread: "读不到战场统计表（仪表盘输出）",
    gearTitle: "随机机器人的装备情况（按等级段）", gearBots: "参与统计的机器人（上线过即可，含离线）", gearIlvl: "平均装备等级", gearEmpty: "空栏位",
    gearSelf: "机器人自己做出来的", gearOther: "别人做的", gearAt: t => t + " 前统计，每小时一次",
    gearHead: ["等级", "机器人", "平均等级", "平均装备等级", "空栏位", "所穿装备品质", "自制", "他人制造", "已附魔"],
    gearEnch: "已附魔件数",
    gearFirst: "首次统计进行中：一分钟内出数据。", gearNone: "数据库里没有随机机器人。",
    gearFail: e => "统计失败：" + e, gearCurve: "逐日变化（按等级段）", gearCurveWait: "每天一个点：曲线从第二天开始有。",
    gearMetric: { ilvl: "平均装备等级", empty: "空栏位占比", ench: "已附魔占比" },
    goldDays: "机器人金币，逐日（30 天）", bgDays: "战场场次，逐日（30 天，按当天最后一次统计）",
    levelDays: "随机机器人等级，逐日（30 天）",
    gearNote: "只统计上线过至少一次的机器人。空栏位：机器人应填的 16 个栏位中为空的（不含衬衣、副手、战袍）。自制：制造者是机器人本人的（CoA Bots 的工匠会给自己做的东西署名）。",
    qualityNames: ["粗糙", "普通", "优秀", "精良", "史诗", "传说", "神器", "传家宝"],
    allKinds: "全部", noEvent: "日志里还没有内容。", eventsHelp: "事件日志文件 最新 200 行，由服务器在事件发生时写入。",
    kind: { invasion: "入侵", rush: "突袭", server_first: "全服首杀", guild: "公会", stuck: "卡住", unstuck: "解卡", boss: "首领", wipe: "团灭", order: "订单", error: "错误" },
    demo: t => t + " 是演示数据：服务器还没有写这些文件（CoA Bots 3.0）。",
    stale: t => "已一段时间没更新：" + t + "。模块停止了写入，或国度已关闭。",
    online: "在线机器人", players: "玩家", inCapitals: "在主城", busy: "在副本", stuck: "卡住", zonesUsed: "有机器人的地区", inBg: "在战场与竞技场", pvpAll: n => "全服共 " + n + " 人在 PvP",
    demoTab: "演示数据：这一页的内容还都不是服务器来的。",
    leveling: "经验追赶", catchOn: "追赶已开启", catchOff: "追赶已关闭（相关设置项 = 0）：机器人按正常速度升级。",
    frontIs: (lv, n) => "玩家进度前沿：等级 " + lv + "（" + n + " 名活跃玩家的中位数）", noFront: n => "没有玩家前沿：" + n + " 名活跃玩家，太少无法计算。",
    surveyed: t => t + " 前统计，每 10 分钟一次", byLevel: "随机机器人按等级分布（含离线）", pcts: (a, b, c) => "p10 " + a + " · p50 " + b + " · p90 " + c,
    hourlyTitle: "机器人等级与玩家前沿，逐小时", front: "玩家前沿", hourlyWait: "每小时一个点：曲线从第二小时开始有。",
    raid: "主城攻城", raidPhase: { gathering: "集结中", assault: "进攻中" }, raidLine: (a, d) => a + " 名进攻 · " + d + " 名防守",
    king: n => "首领血量 " + n + " %", stepOf: (a, b) => "第 " + a + "/" + b + " 步", assaultAt: "进攻",
    realNow: "实例里的真实队伍", simNow: "模拟副本", bgNow: "战场与竞技场", bgSimOff: "模拟战场：已关闭。", bgSimTitle: "模拟",
    noRealBg: "当前没有人在战场或竞技场。", lastReal: "最近真实场次", lastSim: "最近模拟场次",
    lootTitle: "掉落：机器人最近的收获", lootSim: "模拟", lootLevel: (c, l) => c + " · 等级 " + l,
    fate: { looted: "在背包里", equipped: "已穿戴", unworn: "未穿戴", listed: "在拍卖行", sold: "已卖出", expired: "拍卖流拍",
      vendor: "卖给商人", disenchanted: "已分解", destroyed: "已销毁", unknown: "未知" },
    fateBy: { player: "卖给玩家", bot: "卖给机器人", ahbot: "卖给拍卖机器人" },
    fateHelp: "物品最后的下落（CoA Economy）：如果物品走了不追踪的路径（交易、邮寄等），则显示未知。",
    fateSummary: "被追踪物品的下落（装绑后统计，最近 30 天）", fateRare: "稀有", fateEpic: "史诗",
    fateLegend: "已卖出 / 卖给商人：实收金币 · 在拍卖行 / 流拍：标价",
    //By leewheel 20261211 上游 3.4.5 改文案：不再指向「聊天」页，改为说明游戏服务器还没写出日志
    lootOff: "还没有掉落日志：游戏服务器尚未写出 掉落日志文件（服务端主配置文件 里的 掉落日志开关）。",
    lootNone: "这个筛选条件下日志里还没有内容。副本与团队副本只有靠机器人模块写入掉落地点才能区分。",
    lootDemo: "演示掉落：日志文件不存在。",
    dcRuns: "副本清理（Dungeon Clear）运行详情", parts: n => "连开 " + n + " 次 dc", leader: "队长", noRealRun: "自服务器启动以来没有真实运行。", noSim: "当前没有模拟副本。", noBg: "当前没有模拟战场。",
    simOff: "模拟副本已关闭：机器人配置文件 里设 相关设置项 = 1。",
    phase: { gathering: "集结中", inside: "副本内", back: "返程中", playing: "进行中" }, faction: { alliance: "联盟", horde: "部落" },
    realSim: (a, b) => a + " 支真实 · " + b + " 支模拟", realOnly: "只有真实队伍", sinceAt: t => "自 " + t + " 起", simItems: n => "今日模拟队伍拾取了 " + n + " 件物品",
    //By leewheel 20261224 回植上游 3.6.0：本周晚间团队与 60 级模拟次数
    raidsTitle: "本周晚间团队副本", raidsNone: "本周还没有晚间团队副本（CoA Bots 3.6.0：相关设置项）。",
    raidLast: d => "上次 " + d + " 晚", raidTonight: "今晚", runs60: (a, b, c) => "今日 60 级机器人：" + a + " 个模拟 1 次 · " + b + " 个 2 次 · " + c + " 个 3 次",
    bgToday: (m, a, h, hon) => "今日：" + m + " 场，联盟胜 " + a + " · 部落胜 " + h + "，" + hon + " 点荣誉", won: side => side + " 获胜", honor: "荣誉",
    everyone: "全部在线", allChars: "在线角色", whoCols: ["玩家", "小号", "机器人", "合计"], split: (p, a, b) => p + " 名玩家 · " + a + " 个小号 · " + b + " 个机器人",
    place: { arena: "竞技场", battleground: "战场", raid: "团队副本", dungeon: "副本", capital: "主城", world: "野外" },
    raidPart: n => "其中 " + n + " 个在团队副本", everyoneHelp: "玩家、他们的小号与队伍机器人、以及随机机器人；每人只计一次，按第一个符合的位置归类：竞技场、战场、团队副本、副本、主城、野外。", soon: "需要 CoA Bots 3.0", perfOff: "这个国度关了性能监控：没有按策略统计的开销。请由管理员在世界服务器控制台开启性能统计开关，或在机器人配置文件里开启。",
    missing: (what, key) => "这个国度还没有" + what + "：在 机器人配置文件 里打开 " + key + " = 1（同时要求 相关设置项 = 1），然后重启国度。",
    noDataYet: "还没有数据：真实与模拟副本队伍需要 CoA Bots 3.0（CoA SquidBot、CoA World、Dungeon Clear）。",
    files: { world: "人口与健康文件（人口数据文件）", economy: "经济文件（经济数据文件）", monde: "世界生活文件（生活数据文件）", events: "日志（事件日志文件）" },
    zones: "他们在哪", capital: "主城", activities: "他们在做什么", souls: "灵魂", surnames: "姓氏", soonL1: "需要 CoA Bots 3.0（L1）", soulsOff: "这个国度关了灵魂系统（相关设置项 = 0）。",
    surnameMode: ["不用", "「机器人」", "从列表取"], surnameHelp: ["机器人只显示名字。", "每个机器人都叫「某某机器人」（与 2.x 一样）。", n => "每个机器人从 " + n + " 个的列表里抽一个姓氏。"],
    mostWorn: "最常穿",
    act: { quest: "做任务", grind: "刷怪", camp: "蹲点", city: "在城里", travel: "赶路", flight: "飞行", wander_random: "闲逛", wander_npc: "拜访 NPC",
      rest: "休息", fish: "钓鱼", gather: "采集", pvp: "PvP", dungeon: "副本（模拟）", idle: "空闲" },
    actFamily: { quest: "做任务", fight: "战斗（刷怪、蹲点、PvP、副本）", town: "在城里", move: "移动中（赶路、飞行、闲逛、拜访 NPC）",
      craft: "采集与钓鱼", rest: "休息或空闲" }, actDetail: "14 种活动明细",
    capitals: "主城", alliance: "联盟", horde: "部落", noCapital: "当前没有机器人在主城。",
    invasionsNow: "入侵", rushesNow: "突袭", guilds: "公会", guildsTop: "成员最多的 15 个", guildOrders: "公会订单", stuck24: "卡住，24 小时", unstuck24: "解卡，24 小时",
    happening: "正在发生", nothingNow: "当前没有入侵或突袭。", ends: "结束于", members: "成员", onlineCol: "全部在线", bank: "银行", openOrders: "未完成订单",
    noGuild: "还没有公会。", noGuildOrder: "没有公会订单。", firsts: "全服首杀", noFirst: "还没有全服首杀。", highlights: "最新亮点",
    noHighlight: "日志里还没有内容。", fromEvents: "在 事件日志文件 里统计", guildOrderState: { shared: "从银行共享", crafted: "已制作", bought: "已购买", none: "未服务", open: "进行中", done: "已完成" },
    botsOnline: "在线机器人", announced: "已宣布", starts: "开始", wave: "波次", nodes: "节点", level: "等级", servedBy: "由", sinceStart: "自服务器启动起",
    smelt: "熔炼，24 小时", disenchant: "分解与勘探，24 小时", fromItems: n => "来自 " + n + " 件物品", fromOre: n => "从 " + n + " 份矿石勘探出", resumed: "启动时校正的拍卖", clock: "拍卖时钟",
    clockOn: "拍卖按游戏时间走：服务器关闭的小时数会补到每个拍卖上。", clockOff: "拍卖按真实时间走（时钟关闭）。",
    offlineAdded: "上次启动时补入", expired: "流拍，24 小时", soldClock: "卖出，24 小时", relisted: "重新上架，24 小时",
    ahbot: "拍卖机器人，24 小时", listed: "上架", bought: "收购", goldIn: "金币流入", goldOut: "金币流出",
    ramping: "爬坡中", rampFoot: (o, t) => o + " / " + t + " 个机器人上线，95% 后 5 分钟开始计 tick", rampLeft: m => "还有 " + m + " 分钟计时",
    maxSinceStart: "自服务器启动起的最大值", stuckSince: t => "自 " + t + " 起卡住的机器人", unstuckSince: t => "自 " + t + " 起解卡", detections: n => n + " 次检测",
    stuckEvents: "来自日志（卡住与解卡）", liveLog: "实时日志", logHelp: "机器人日志文件 最新几行，每 15 秒重读一次。", logFilter: "筛选",
    noLog: "这个国度没有 机器人日志文件。", noMatch: "没有匹配的行。",
    soul: { lazy: "懒散", quester: "任务型", wanderer: "漫游型", trader: "经商型", pvp: "PvP 型" },
    auctions: "拍卖", goldAll: "流通中的金币", goldBots: "机器人持有", sold24: "卖出，24 小时", crafted24: "制作，24 小时", ordersTile: "订单（最近 50 个）", refusedN: n => "被拒 " + n + " 次", goldWait: "10 分钟内首次统计", needs: what => "还没有数据：需要模块设置里的" + what + "。", nothing24: "最近 24 小时还没有内容。", noAuction: "当前没有拍卖。",
    categories: "分类价格", cat: "分类", avg: "均价", band: "低 · 常见 · 高", volume: "24 小时售出",
    topSales: "最畅销，24 小时", crafts: "制作，24 小时", orders: "发给工匠机器人的订单", item: "物品", qty: "数量", gold: "金币",
    orderState: { mailed: "已邮寄", refused: "已拒绝", busy: "忙碌" },
    by: "由", forWhom: "给", profit: "利润", auctionsWeek: "拍卖，48 小时",
    runsToday: "今日运行", cleared: "通关", wipes: "团灭", bossKills: "击杀首领", running: "当前进行中",
    noRun: "当前没有队伍在副本里。", dungeon: "副本", runs: "次数", median: "中位", best: "最佳", started: "开始于",
    bosses: "个首领", lastRuns: "最近运行", result: { clear: "通关", wipe: "团灭", aborted: "中止", setup_failed: "启动失败", left: "离开" }, difficulty: ["", "英雄", "神话"], perDungeon: "按副本", byBand: "按等级段（队伍平均等级）：先真实队伍，再模拟队伍", band: "等级",
    tick: "世界 tick", tickFoot: (p, m) => (p === null ? "" : "p95 " + p + " 毫秒 · ") + (m === null ? "" : "最大 " + m + " 毫秒"), botsCpu: "每次 tick 的机器人耗时", botsCpuFoot: p => "p95 " + p + " 毫秒",
    build: "快照开销", buildFoot: "在世界线程上，全部文件", strategies: "按策略的开销，每次 tick 微秒",
    stuckList: "卡住的机器人", noStuck: "没有机器人卡住。", since: "自", tickChart: "tick（毫秒），6 小时", botsChart: "在线机器人，6 小时", curveWait: "曲线随读数自己生长：这一页打开时每 5 分钟一个点。",
    actionsSoon: "对机器人的指令（停止、恢复、召唤、解卡）会随模块一起到来，通过世界控制台执行。",
  
    bgBought: (p, shop) => "今日购买的荣誉装备：" + p + " 场模拟战场" + (shop === null ? "" : "，" + shop + " 次荣誉轮次（真实战场）"),
    //By leewheel 20261230 补齐上游 3.7 新增中文词条（36 条）：竞技场目标/在线、等级分布、人口新血、副本清理判定、团队副本安排
    arenaGoal: (p, m) => p !== "0" ? "参加竞技场的机器人（正在对战或排队）：服务器目标是 " + p + " % 的机器人" + (m ? "，最多 " + m + " % 的在线 60 级机器人。" : "。") : "目标 0%：机器人之间不进行 2v2 或 3v3 对战；机器人队伍仍会与玩家对战。",
    arenaNow: (n, p) => "当前在竞技场：" + n + " 个机器人，占在线机器人的 " + p + " %。",
    bgBracket: "战场等级段", bossSkipped: n => "跳过 " + n + " 个首领",
    skippedWhy: { unreachable: "无法到达", player: "玩家要求" },
    clearOf: n => "可判断的 " + n + " 次运行中", clearNone: "这些副本无法给出该信息",
    clearHelp: "已通关：最后一个首领已倒下。显示为短横线：游戏无法判断，例如队伍中途进入只打掉部分区域，或开始运行时首领已死亡。",
    countedAgo: t => t + " 前统计",
    dayHead: "今日：", dayRuns: (t, n) => "今日副本 " + t + " 次", dayRaid: r => "团队副本 " + r + " 次",
    dayBg: (t, n) => "今日战场 " + t + " 场", dayTop: (t, n) => "今日 60 级机器人新增 " + t + " 个",
    pctName: { p10: "10% 的机器人处于该等级或以下", p50: "半数机器人处于该等级或以下", p90: "90% 的机器人处于该等级或以下" },
    people: "新血", peopleOn: "在线", peopleOff: "储备中",
    peopleMade: (n, d) => "自开服以来共有 " + n + " 个角色从 1 级重新开始" + (d === null ? "" : "，最近一天 " + d + " 个"),
    peopleProtected: n => n + " 个受保护、永不替换（例如与玩家关联的）",
    peopleRecycled: (n, d) => n + " 个练到 60 级并被替换，今日 " + d + " 个",
    perfNone: "未统计（性能监控未开启）",
    raidDaily: "每晚", raidNights: d => "已进行：" + d, raidDays: (d, h) => "计划：" + d + h,
    raidGroups: (a, h) => "队伍：" + a + " · " + h,
    spreadTitle: "机器人等级分布（逐日）", spreadHelp: "至少玩过一次的机器人（不论在线与否）。每天一个点，保留 90 天。",
    spreadGroups: { to19: "1-19 级", to39: "20-39 级", to59: "40-59 级", cap: "60 级" },
    spreadOld: { to19: "1-20 级", to39: "21-40 级" }, spreadMerged: "41-60 级",
    spreadSplit: day => day + " 之前的统计没有单独区分 60 级，且分段高了一级（1-20、21-40、41-60）。",
    spreadLow: p => "只有 " + p + " % 的机器人低于 20 级：新玩家遇到的同等级机器人很少。",
    spreadShare: p => p + " %", spreadWeek: (n, days) => (n > 0 ? "+" : "") + num(n) + "，共 " + days + " 天",
    waiting: what => "正在等待第一次统计（" + what + "）：服务器在页面请求后写入，通常两分钟内完成。",},
};
const bgName = (w, name) => (w.bgNames || {})[name] || name;     // the server gives the English one
// A visitor of the public page is never told what to set on the server: same facts, no option nor file name.
const VISITOR_WORDS = {
  en: { waiting: () => "Waiting for the first survey.", missing: "No data here for the moment.", buysNone: "No buy noted yet.",
    catchOff: "Catch-up off: the bots level at the normal pace.", lootOff: "No loot noted yet.", simOff: "Simulated dungeons are off.",
    raidsNone: "No evening raid yet this week.", perfOff: "No cost by strategy on this realm.", soulsOff: "Souls are off on this realm.",
    capNone: "Nothing noted yet about the city squares (once an hour).", enchNone: "Nothing noted yet about the enchanters (once an hour).",
    logHelp: "The server's newest lines, read again every 15 s.", noLog: "Nothing to show here.", perfNone: "not measured", files: {} },
  fr: { waiting: () => "En attente du premier relevé.", missing: "Pas de données ici pour le moment.", buysNone: "Aucun achat noté pour l’instant.",
    catchOff: "Rattrapage coupé : les bots montent au rythme normal.", lootOff: "Pas encore de butin noté.", simOff: "Les donjons simulés sont coupés.",
    raidsNone: "Pas encore de raid du soir cette semaine.", perfOff: "Pas de coût par stratégie sur ce royaume.", soulsOff: "Les âmes sont coupées sur ce royaume.",
    capNone: "Rien de noté pour l’instant sur les places des capitales (une fois par heure).", enchNone: "Rien de noté pour l’instant sur les enchanteurs (une fois par heure).",
    logHelp: "Les dernières lignes du serveur, relues toutes les 15 s.", noLog: "Rien à montrer ici.", perfNone: "non mesuré", files: {} },
  //By leewheel 20261230 补齐中文词表：访客页的世界生活提示（公开页面不带配置项名）
  zh: { waiting: () => "正在等待第一次统计。", missing: "这里暂时还没有数据。", buysNone: "还没有采购记录。",
    catchOff: "已关闭追赶：机器人按正常速度升级。", lootOff: "还没有掉落记录。", simOff: "模拟副本已关闭。",
    raidsNone: "本周还没有晚间团队副本。", perfOff: "本国度没有按策略的开销统计。", soulsOff: "本国度已关闭灵魂系统。",
    capNone: "主城广场暂时还没有记录（每小时一次）。", enchNone: "附魔师暂时还没有记录（每小时一次）。",
    logHelp: "服务器最新日志，每 15 秒重读一次。", noLog: "这里没有可显示的内容。", perfNone: "未统计", files: {} },
};
// The shared page: the sentences above, given back by the server to a signed-in administrator only (access.js, /tips).
let TIPS = null;
const VW = () => {
  const words = VIVANT_WORDS[lang] || VIVANT_WORDS.en;
  return PUBLIC ? { ...words, ...(VISITOR_WORDS[lang] || VISITOR_WORDS.en), ...(TIPS ? TIPS[lang] || TIPS.en : {}) } : words;
};
let VIVANT = null, VIVANT_TAB = "population", vivantTimer = null, VIVANT_API = null;
/* private:start */VIVANT_API = "/api/vivant";/* private:end */
const SOUL_COLORS = { lazy: "var(--text-muted)", quester: "var(--gold)", wanderer: "#7d9cc4", trader: "var(--accent)", pvp: "var(--horde)" };
const ACT_COLORS = { quest: "var(--gold)", grind: "#c96b3a", camp: "#a0522d", city: "var(--accent)", travel: "#7d9cc4", flight: "#9fb8d8",
  wander_random: "#6b8f71", wander_npc: "#8fbf8f", rest: "#8a8070", fish: "#3fa7d6", gather: "#5aa05a", pvp: "var(--horde)", dungeon: "#b36df2", idle: "var(--text-muted)" };
let VIVANT_LOGQ = "";
const ACT_FAMILY = { quest: "quest", grind: "fight", camp: "fight", pvp: "fight", dungeon: "fight", city: "town", travel: "move", flight: "move",
  wander_random: "move", wander_npc: "move", fish: "craft", gather: "craft", rest: "rest", idle: "rest" };
const FAMILY_COLORS = { quest: "var(--gold)", fight: "#c96b3a", town: "var(--accent)", move: "#7d9cc4", craft: "#5aa05a", rest: "var(--text-muted)" };

async function loadVivant() {
  VIVANT = await getJson(VIVANT_API || realmFile("vivant.json")).catch(error => ({ error: String(error) }));
  renderVivant();
}

function vivantFigures(tiles) {
  return '<div class="figures">' + tiles.map(f => '<div class="figure"><div class="label">' + esc(f[0]) + '</div><div class="value num">' +
    f[1] + '</div><div class="foot">' + esc(f[2] || "") + "</div></div>").join("") + "</div>";
}

const qualityName = (name, quality) => '<span style="color:' + (QUALITY_COLORS[quality] || "#eee") + '">[' + esc(name) + "]</span>";
const duration = s => Math.floor(s / 60) + ":" + String(Math.round(s % 60)).padStart(2, "0");

function renderVivant() {
  const host = document.getElementById("vivantPage");
  if (!host || !VIVANT) return;
  const w = VW();
  if (VIVANT.error && !VIVANT.world) { host.innerHTML = '<div class="banner">' + esc(serverSays(VIVANT.error)) + "</div>"; return; }
  // No tabs any more (the user, 05/12): each part has its menu entry. Living world: what the bots do, the world's life and
  // their gear; Economy (with the auction house below where the page has one); Groups & dungeons; the health of the bots is
  // the administrators' (Server control > Bots health, "#vivant/health").
  VIVANT_TAB = typeof VIEW === "string" && VIVANT_VIEWS[VIEW] ? VIEW : "vivant";
  const tabs = "";
  const banners = (VIVANT.demo && VIVANT.demo.length ? '<div class="banner">' + esc(w.demo(VIVANT.demo.join(", "))) + "</div>" : "") +
    (VIVANT.stale && VIVANT.stale.length ? '<div class="banner">' + esc(w.stale(VIVANT.stale.join(", "))) + "</div>" : "");
  const typing = document.activeElement && document.activeElement.id === "vvLogQ";
  host.innerHTML = banners + (tabs ? '<div class="tabs" role="tablist">' + tabs + "</div>" : "") + '<div id="vivantBody"></div>';
  const vbody = document.getElementById("vivantBody");
  // A file the realm does not write: say which option makes it, never made-up or zero figures.
  const parts = VIVANT_VIEWS[VIVANT_TAB];
  vbody.innerHTML = parts.map(k => '<div class="vivant-part" data-part="' + k + '">' + (parts.length > 1 ? '<h2 class="part-title">' + esc(w.tabs[k]) + "</h2>" : "") +
    '<div class="vivant-part-body"></div></div>').join("");
  for (const k of parts) vivantPart(k, vbody.querySelector('[data-part="' + k + '"] .vivant-part-body'), w);
  // Equipment right under Everyone online (the user, 05/12: "important").
  const gear = vbody.querySelector('[data-part="equipment"]'), spot = document.getElementById("vvAfterEveryone");
  if (gear && spot) spot.replaceWith(gear);
  if (VIVANT_TAB === "vivant/health" || VIVANT_TAB === "control") {           // the world's journal, under the health of the world (6 tabs became 5)
    vbody.insertAdjacentHTML("beforeend", capitalsCard(w) + (PUBLIC ? "" : '<div id="vvEvents"></div>'));
    if (!PUBLIC) vivantEvents(document.getElementById("vvEvents"), w);
  }
  restoreFolds(vbody);
  const q = document.getElementById("vvLogQ");
  if (q && typing) { q.focus(); q.setSelectionRange(q.value.length, q.value.length); }
}

const VIVANT_VIEWS = { vivant: ["population", "monde", "equipment"], economy: ["economy", "enchanters"], loot: ["loot"], groups: ["groups"], "vivant/health": ["health"], control: ["health"] };
// A file not there: its first survey may still come (the server writes only once a page asks), else its option is off.
const missingText = (w, topic) => (VIVANT.waiting || []).includes(topic) ? w.waiting(w.files[topic])
  : [w.files[topic], OPTION_KEYS[topic] || (TIPS && TIPS.options[topic])].reduce((text, part) => text.replace("%s", part), w.missing);
function vivantPart(tab, body, w) {
  const topic = { population: "world", monde: "monde", economy: "economy", groups: "groups", health: "world" }[tab];   // equipment: the database
  if ((VIVANT.missing || []).includes(topic)) {
    const first = ["world", "monde"].find(k => (VIVANT.waiting || []).includes(k));      // groups come from both
    const say = topic !== "groups" ? missingText(w, topic) : first ? missingText(w, first) : w.noDataYet;
    body.innerHTML = '<section class="card"><p class="empty">' + esc(say) + "</p></section>";
  } else ({ population: vivantPopulation, monde: vivantMonde, economy: vivantEconomy, enchanters: vivantEnchanters, equipment: vivantEquipment, groups: vivantGroups, loot: vivantLoot, health: vivantHealth })[tab](body, w);
}

function topicError(data) { return data && data.error ? '<div class="banner">' + esc(serverSays(data.error)) + "</div>" : ""; }

function vivantPopulation(body, w) {
  const d = VIVANT.world || {};
  const zones = d.zones || [], acts = d.activities || {}, h = d.health || {};
  const capitals = zones.filter(z => z.capital).reduce((s, z) => s + z.bots, 0);
  // world.json "everyone" (SquidBot d2ce3948): players, alts and random bots together; the other fields count random bots only.
  const ev = d.everyone && d.everyone.total ? d.everyone : null;
  const all = m => (m ? (m.players || 0) + (m.alts || 0) + (m.bots || 0) : 0);
  const at = k => all(ev && ev.places && ev.places[k]);
  const total = ev ? all(ev.total) : 0;
  const head = ev ? [[w.allChars, num(total), w.split(num(ev.total.players || 0), num(ev.total.alts || 0), num(ev.total.bots || 0))],
      [w.players, num(ev.total.players || 0), num(ev.total.alts || 0) + " alts"],
      [w.inCapitals, num(at("capital")), Math.round(at("capital") / Math.max(1, total) * 100) + " %"],
      [w.busy, num(at("dungeon") + at("raid")), at("raid") ? w.raidPart(num(at("raid"))) : ""]]
    : [[w.online, num(d.online), ""], [w.players, num(d.players), ""],
      [w.inCapitals, num(capitals), Math.round(capitals / Math.max(1, d.online) * 100) + " %"], [w.busy, num(acts.dungeon), ""]];
  const bgCount = ev ? at("battleground") + at("arena") : zones.filter(z => z.pvp ?? BG_MAPS.has(z.map)).reduce((s, z) => s + z.bots, 0);
  const whoRow = (label, m) => "<tr><td>" + esc(label) + '</td><td class="r">' + num((m || {}).players || 0) + '</td><td class="r">' + num((m || {}).alts || 0) +
    '</td><td class="r">' + num((m || {}).bots || 0) + '</td><td class="r"><strong>' + num(all(m)) + "</strong></td></tr>";
  const everyoneCard = !ev ? "" : '<section class="card"><h2>' + esc(w.everyone) + '</h2><p class="meta">' + esc(w.everyoneHelp) +
    '</p><div class="scroll"><table><thead><tr><th></th>' + w.whoCols.map(c => '<th class="r">' + esc(c) + "</th>").join("") + "</tr></thead><tbody>" +
    ["arena", "battleground", "raid", "dungeon", "capital", "world"].filter(k => at(k)).map(k => whoRow(w.place[k], ev.places[k])).join("") +
    (ev.factions ? whoRow(w.alliance, ev.factions.alliance) + whoRow(w.horde, ev.factions.horde) : "") + whoRow(w.whoCols[3], ev.total) + "</tbody></table></div>" + arenaLine(w, VIVANT) + "</section>";
  body.innerHTML = topicError(d) + daySentence(w) + vivantFigures(head.concat([
    h.stuck ? [w.stuck, num(h.stuck.length), ""] : [stuckLabel(w, (stuckDay() || {}).since), (stuckDay() || {}).count || "–", stuckDay() ? (stuckDay().journal ? w.fromEvents : "") : w.soon],
    [w.inBg, num(bgCount), acts.pvp == null || ev ? "" : w.pvpAll(num(acts.pvp))]])) +
    // What they do and the capitals first (the user, 05/12: "une donnée importante"), Most talkative beside them.
    '<div class="grid two"><section class="card"><h2>' + esc(w.activities) + '</h2><div class="splits" id="vvActFamilies"></div>' +
    fold("acts", w.actDetail, '<div class="splits" id="vvActs"></div>') +
    '<h2 class="later">' + esc(w.capitals) + '</h2><div class="splits" id="vvCaps"></div>' +
    fold("souls", w.settingsLike, '<h2 class="later">' + esc(w.souls) + '</h2><div class="splits" id="vvSouls"></div>' +
      '<h2 class="later">' + esc(w.surnames) + '</h2><div id="vvSurname"></div>') + "</section>" +
    // Where they are left (the user, 05/12: Overview shows the zones already). Most talkative beside What they do
    // (the user, 05/12: not worth a menu link of its own).
    '<section class="card"><h2>' + esc(W.chatTitle) + ' <span class="sub" id="chatSub"></span></h2><div class="talkers" id="chat"></div></section></div>' +
    everyoneCard + spreadCard(w, (VIVANT.gear || {}).days) + peopleCard(w, VIVANT.people) + '<div id="vvAfterEveryone"></div>' + levelingCard(w, d.leveling);
  if (typeof renderChat === "function") renderChat();
  if (d.leveling && document.getElementById("vvHourly")) levelCharts(w, d.leveling);
  dayLines(document.getElementById("vvLevelDays"), w, (VIVANT.gear || {}).days, [["p90", "var(--gold-bright)"], ["p50", "var(--gold)"], ["p10", "#c96b3a"]]
    .map(l => ({ name: w.pctName[l[0]], colour: l[1], get: p => (p.spread || {})[l[0]] })), w.levelDays, 30);
  const caps = zones.filter(z => z.capital), capHost = document.getElementById("vvCaps");
  if (!caps.length) capHost.innerHTML = '<p class="empty">' + esc(w.noCapital) + "</p>";
  else splitBar(capHost, caps.map((z, i) => ({ label: z.name || "#" + z.zone, count: z.bots,
    color: ["var(--gold)", "var(--horde)", "#7d9cc4", "#c96b3a", "var(--accent)", "#b36df2"][i % 6] })));
  // 14 activities read better as 6 families; the 14 stay one click away (the user's cleanup, 24/11: folded, nothing removed).
  const families = {};
  for (const k of Object.keys(acts)) { const f = ACT_FAMILY[k] || "rest"; families[f] = (families[f] || 0) + (acts[k] || 0); }
  splitBar(document.getElementById("vvActFamilies"), Object.keys(families).filter(f => families[f]).sort((a, b) => families[b] - families[a])
    .map(f => ({ label: w.actFamily[f], count: families[f], color: FAMILY_COLORS[f] })));
  splitBar(document.getElementById("vvActs"), Object.keys(acts).filter(k => acts[k]).sort((a, b) => acts[b] - acts[a]).map(k => ({ label: w.act[k] || k, count: acts[k], color: ACT_COLORS[k] || "var(--gold)" })));
  const souls = d.souls, soulHost = document.getElementById("vvSouls");
  if (!souls) soulHost.innerHTML = '<p class="empty">' + esc((VIVANT.demo || []).includes("world") ? w.soonL1 : w.soulsOff) + "</p>";
  else splitBar(soulHost, Object.keys(SOUL_COLORS).map(k => ({ label: w.soul[k], count: souls[k] || 0, color: SOUL_COLORS[k] })));
  const sn = d.surname, snHost = document.getElementById("vvSurname");
  if (!sn) { snHost.innerHTML = '<p class="empty">' + esc(w.soonL1) + "</p>"; return; }
  const help = w.surnameHelp[sn.mode];
  snHost.innerHTML = '<div class="tabs" aria-label="' + esc(w.surnames) + '">' + w.surnameMode.map((label, mode) =>
    '<button type="button" disabled aria-selected="' + (mode === sn.mode) + '">' + esc(label) + "</button>").join("") + "</div>" +
    '<p class="meta">' + esc(typeof help === "function" ? help(sn.list_size || 0) : help) + "</p>" +
    (sn.mode === 2 && sn.top && sn.top.length ? '<p class="meta"><strong>' + esc(w.mostWorn) + '</strong></p><div id="vvSurnameTop"></div>' : "");
  if (sn.mode === 2 && sn.top && sn.top.length) rankedList(document.getElementById("vvSurnameTop"), sn.top.slice().sort((a, b) => b.bots - a.bots),
    { value: r => r.bots, unit: "bots", line2: () => "" });
}

const DAY = 86400;
const OPTION_KEYS = { /* private:start */world: "AiPlayerbot.CoaLive.DataFile.Enable",/* private:end */ /* private:start */economy: "AiPlayerbot.CoaEconomy.DataFile.Enable",/* private:end */
  /* private:start */monde: "AiPlayerbot.CoaWorld.StateFile.Enable",/* private:end */ /* private:start */events: "AiPlayerbot.CoaWorld.Events.Enable" /* private:end */};
// Battlegrounds and arenas (map ids): world.json counts their bots under "pvp", never under "dungeon".
const BG_MAPS = new Set([30, 489, 529, 566, 607, 628, 559, 562, 572, 617, 618, 1681, 1682, 1911]);   // without the map's own type (z.pvp)
const recentEvents = (kinds, span) => (VIVANT.events || []).filter(e => kinds.includes(e.kind) && (!span || Date.now() / 1000 - e.at < span));
// Stuck bots over 24 h: CoA World's own count (monde.json) when it writes one; the 200 journal lines cover only minutes on a big realm.
function stuckDay() {
  const rec = !(VIVANT.demo || []).includes("monde") && VIVANT.monde && VIVANT.monde.recovery_24h;
  if (rec) return { count: num(rec.stuck), journal: false, since: rec.since, events: rec.stuck_events };
  return VIVANT.events ? { count: num(recentEvents(["stuck"], DAY).length), journal: true } : null;
}

// "Stuck, 24 h", or "since 16:32" while the server has run less than a day (monde.json recovery_24h.since).
const stuckLabel = (w, since, other) => since && since > Date.now() / 1000 - DAY + 60 ?
  (other ? w.unstuckSince : w.stuckSince)(new Date(since * 1000).toLocaleTimeString([], { hour: "2-digit", minute: "2-digit" })) : (other ? w.unstuck24 : w.stuck24);

const cityName = key => String(key || "").replace(/(^|[_-])(\w)/g, (m, sep, c) => (sep ? " " : "") + c.toUpperCase());

// XP catch-up (CoA SquidBot, world.json "leveling"): the players' front, the random bots by level, the hourly percentiles.
function levelingCard(w, lv) {
  if (!lv) return "";
  const bots = lv.bots || [];
  const pct = q => { const total = bots.reduce((a, b) => a + b, 0); let run = 0; for (let i = 0; i < bots.length; i++) { run += bots[i]; if (run >= total * q) return i + 1; } return 0; };
  const top = Math.max(1, ...bots);
  const bars = bots.map((n, i) => '<i title="' + esc((lang === "fr" ? "niveau " : (lang === "zh" ? "等级 " : "level ")) + (i + 1) + " : " + num(n) + " bots") + '" style="height:' +
    (n ? Math.max(4, Math.sqrt(n / top) * 100) : 0) + '%"></i>').join("");
  return '<section class="card"><h2>' + esc(w.leveling) + '</h2><p class="meta"><strong>' + esc(lv.catchUp ? w.catchOn : w.catchOff) + "</strong>" +
    (lv.catchUp ? " · " + esc(lv.front ? w.frontIs(lv.front, num(lv.humans || 0)) : w.noFront(num(lv.humans || 0))) : "") +
    (lv.surveyedAt ? " · " + esc(w.surveyed(ago(lv.surveyedAt))) : "") + "</p>" +
    '<p class="meta">' + esc(w.byLevel) + " · " + esc(w.pcts(pct(.1), pct(.5), pct(.9))) + " · " + esc(w.spreadOnStats) + "</p>" +
    '<h2 class="later">' + esc(w.hourlyTitle) + '</h2><div class="chart" id="vvHourly"></div>' +
    '<h2 class="later">' + esc(w.levelDays) + '</h2><div class="chart" id="vvLevelDays"></div></section>';
}

function levelCharts(w, lv) {
  const host = document.getElementById("vvHourly"), pts = (lv.hourly || []).slice().sort((a, b) => a.at - b.at);
  if (pts.length < 2) { host.innerHTML = '<p class="empty">' + esc(w.hourlyWait) + "</p>"; return; }
  const W0 = 640, H0 = 180, L = 30, R = 8, T = 8, B = 22;
  const lines = [["p90", "var(--gold-bright)"], ["p50", "var(--gold)"], ["p10", "#c96b3a"], ["front", "var(--accent)"]];
  const vals = pts.flatMap(p => lines.map(l => p[l[0]]).filter(v => v));
  const lo = Math.max(1, Math.min(...vals) - 2), hi = Math.max(...vals) + 1;
  const x = i => L + (W0 - L - R) * i / (pts.length - 1), y = v => T + (H0 - T - B) * (1 - (v - lo) / Math.max(1, hi - lo));
  const path = key => pts.map((p, i) => p[key] ? (i && pts[i - 1][key] ? "L" : "M") + x(i).toFixed(1) + " " + y(p[key]).toFixed(1) : "").join(" ");
  const hh = t => new Date(t * 1000).toLocaleTimeString([], { hour: "2-digit", minute: "2-digit" });
  host.innerHTML = '<svg viewBox="0 0 ' + W0 + " " + H0 + '" role="img" aria-label="' + esc(w.hourlyTitle) + '" style="width:100%;height:auto">' +
    [lo, Math.round((lo + hi) / 2), hi].map(v => '<line x1="' + L + '" x2="' + (W0 - R) + '" y1="' + y(v) + '" y2="' + y(v) + '" stroke="var(--hairline)"/><text x="' + (L - 4) +
      '" y="' + (y(v) + 4) + '" text-anchor="end" font-size="10" fill="var(--text-muted)">' + v + "</text>").join("") +
    lines.map(l => '<path d="' + path(l[0]) + '" fill="none" stroke="' + l[1] + '" stroke-width="2"' + (l[0] === "front" ? ' stroke-dasharray="5 4"' : "") + "/>").join("") +
    '<text x="' + L + '" y="' + (H0 - 6) + '" font-size="10" fill="var(--text-muted)">' + hh(pts[0].at) + '</text><text x="' + (W0 - R) + '" y="' + (H0 - 6) +
    '" text-anchor="end" font-size="10" fill="var(--text-muted)">' + hh(pts[pts.length - 1].at) + "</text></svg>" +
    '<p class="meta">' + lines.map(l => '<span style="color:' + l[1] + '">■</span> ' + esc(l[0] === "front" ? w.front : w.pctName[l[0]])).join(" &nbsp; ") + "</p>";
}

function vivantMonde(body, w) {
  const d = VIVANT.monde || {};
  const inv = d.invasions || [], rush = d.rushes || [], guilds = d.guilds || [], gorders = d.guild_orders || (VIVANT.world || {}).guild_orders || [];
  const rec = d.recovery_24h || { stuck: recentEvents(["stuck"], DAY).length, unstuck: recentEvents(["unstuck"], DAY).length, events: true };
  const firsts = d.server_firsts && d.server_firsts.length ? d.server_firsts.map(f => ({ at: f.at, text: f.what + (f.guild ? " <" + f.guild + ">" : ""), bot: f.by }))
    : recentEvents(["server_first"]).map(e => ({ at: e.at, text: e.text, bot: e.bot }));
  const clock = t => new Date(t * 1000).toLocaleTimeString([], { hour: "2-digit", minute: "2-digit" });
  const when = x => x.state === "announced" ? w.announced + (x.starts ? " · " + w.starts + " " + clock(x.starts) : "")
    : (x.since ? w.since + " " + ago(x.since) : "") + (x.ends ? " · " + w.ends + " " + clock(x.ends) : "");
  const bits = list => list.filter(Boolean).map(esc).join(" · ");
  const now = inv.map(i => '<div class="zone-row"><div><strong>' + esc(w.kind.invasion) + " · " + esc(i.name || "#" + i.zone) + (i.site ? " (" + esc(i.site) + ")" : "") +
      '</strong><div class="meta">' + bits([i.kind, i.level ? w.level + " " + i.level : "", i.wave ? w.wave + " " + i.wave : "", when(i)]) +
      '</div></div><div class="meta">' + count(i.bots) + " bots</div></div>")
    .concat(rush.map(r => '<div class="zone-row"><div><strong>' + esc(w.kind.rush) + " · " + esc(r.what || "") + " · " + esc(r.area || r.name || "#" + r.zone) +
      '</strong><div class="meta">' + bits([r.area && r.name ? r.name : "", r.level ? w.level + " " + r.level : "", r.nodes != null ? r.nodes + " " + w.nodes : "", when(r)]) +
      '</div></div><div class="meta">' + count(r.bots) + " bots</div></div>")).join("");
  const queue = guilds.some(g => g.orders_open != null);   // CoA World serves an order at once: no queue, orders_open null
  // The 15 guilds with the most members (the user, 05/12: the whole list was too long), then the most online.
  const guildRows = guilds.slice().sort((a, b) => (b.members || 0) - (a.members || 0) || (b.online || 0) - (a.online || 0)).slice(0, 15).map(g => "<tr><td>&lt;" + esc(g.name) + '&gt;</td><td class="r">' + count(g.members) +
    '</td><td class="r">' + count(g.bots) + '</td><td class="r">' + count(g.online) + '</td><td class="r">' + money(g.bank_gold) +
    (queue ? '</td><td class="r">' + count(g.orders_open) : "") + "</td></tr>").join("");
  const orderRows = gorders.slice().sort((a, b) => b.at - a.at).map(o => "<tr><td>" + qualityName(o.name || "#" + o.item, o.quality) + " × " + count(o.count) +
    '<div class="meta">&lt;' + esc(o.guild) + "&gt;" + (o.by ? " · " + esc(w.servedBy) + " " + esc(o.by) : "") + "</div></td><td>" + esc(w.guildOrderState[o.state] || o.state) +
    '</td><td class="r meta">' + esc(ago(o.at)) + "</td></tr>").join("");
  const line = e => '<tr><td class="meta">' + esc(ago(e.at)) + "</td><td>" + (e.bot ? "<strong>" + esc(e.bot) + "</strong> " : "") + esc(e.text) + "</td></tr>";
  const raid = d.capital_raid && d.capital_raid.running;
  const raidRow = !raid ? "" : '<div class="zone-row"><div><strong>' + esc(w.raid) + " · " + esc(cityName(raid.city)) + " · " +
    esc(raid.attackers === "horde" ? w.horde : w.alliance) + '</strong><div class="meta">' +
    bits([w.raidPhase[raid.phase] || raid.phase, raid.steps ? w.stepOf(raid.step, raid.steps) : "", w.raidLine(num(raid.bots || 0), num(raid.defenders || 0)),
      raid.phase === "assault" && raid.kingHealthPct != null ? w.king(raid.kingHealthPct) : "",
      raid.phase === "gathering" && raid.assaultAt ? w.assaultAt + " " + clock(raid.assaultAt) : "", raid.endsAt ? w.ends + " " + clock(raid.endsAt) : ""]) +
    "</div></div></div>";
  const lastFew = recentEvents(["invasion", "rush", "guild", "server_first"]).slice(0, 15).map(e => '<tr><td class="meta">' + esc(ago(e.at)) +
    '</td><td><span style="color:' + (KIND_COLORS[e.kind] || "var(--text-muted)") + '">' + esc(w.kind[e.kind] || e.kind) + "</span></td><td>" +
    (e.bot ? "<strong>" + esc(e.bot) + "</strong> " : "") + esc(e.text) + "</td></tr>").join("");
  const table = (head, rows, why) => rows ? '<div class="scroll"><table>' + (head ? "<thead><tr>" + head + "</tr></thead>" : "") + "<tbody>" + rows + "</tbody></table></div>"
    : '<p class="empty">' + esc(why) + "</p>";
  body.innerHTML = topicError(d) + vivantFigures([[w.invasionsNow, num(inv.length), raid ? w.raid + " · " + (w.raidPhase[raid.phase] || raid.phase) : ""], [w.rushesNow, num(rush.length), ""], [w.guilds, num(guilds.length), ""],
    [w.guildOrders, num(gorders.length), w.sinceStart],
    [stuckLabel(w, rec.since), count(rec.stuck), rec.events ? w.fromEvents : rec.stuck_events != null ? w.detections(num(rec.stuck_events)) : ""],
    [stuckLabel(w, rec.since, true), count(rec.unstuck), rec.events ? w.fromEvents : rec.unstuck_events != null ? w.detections(num(rec.unstuck_events)) : ""]]) +
    '<div class="grid two"><section class="card"><h2>' + esc(w.happening) + "</h2>" + (raidRow + now || '<p class="empty">' + esc(w.nothingNow) + "</p>") + "</section>" +
    '<section class="card"><h2>' + esc(w.firsts) + "</h2>" + table("", firsts.slice(0, 12).map(line).join(""), w.noFirst) + "</section></div>" +
    '<div class="grid two"><section class="card"><h2>' + esc(w.guilds) + (guilds.length > 15 ? ' <span class="sub">' + esc(w.guildsTop) + "</span>" : "") + "</h2>" + table("<th></th><th class=\"r\">" + esc(w.members) + '</th><th class="r">' + esc(w.botsOnline) + '</th><th class="r">' +
      esc(w.onlineCol) + '</th><th class="r">' + esc(w.bank) + "</th>" + (queue ? '<th class="r">' + esc(w.openOrders) + "</th>" : ""), guildRows, w.noGuild) + "</section>" +
    '<section class="card"><h2>' + esc(w.guildOrders) + "</h2>" + table("", orderRows, w.noGuildOrder) + "</section></div>" +
    '<section class="card"><h2>' + esc(w.highlights) + "</h2>" + table("", lastFew, w.noHighlight) + "</section>";
}

const PROFESSIONS = { 164: ["Blacksmithing", "Forge"], 165: ["Leatherworking", "Travail du cuir"], 171: ["Alchemy", "Alchimie"], 182: ["Herbalism", "Herboristerie"],
  185: ["Cooking", "Cuisine"], 186: ["Mining", "Minage"], 197: ["Tailoring", "Couture"], 202: ["Engineering", "Ingénierie"], 333: ["Enchanting", "Enchantement"],
  356: ["Fishing", "Pêche"], 393: ["Skinning", "Dépeçage"], 755: ["Jewelcrafting", "Joaillerie"], 773: ["Inscription", "Calligraphie"], 129: ["First Aid", "Secourisme"] };
const money = v => (v === null || v === undefined ? "–" : coins(v));
const count = v => (v === null || v === undefined ? "–" : num(v));

function vivantEconomy(body, w) {
  // Nulls are real: gold before the first query, prices without buyouts, bands without Market.Enable.
  const d = VIVANT.economy || {};
  const cats = d.categories || [], orders = d.orders || [], crafts = d.crafts_24h || [], sales = d.top_sales_24h || [];
  const known = cats.filter(c => c.volume_24h !== null && c.volume_24h !== undefined);
  const sold = known.length ? known.reduce((s, c) => s + c.volume_24h, 0) : null, crafted = crafts.reduce((s, c) => s + (c.count || 0), 0);
  const className = c => c.name || (SW().mkClass[c.class] || "#" + c.class);
  const band = c => (c.low === null && c.usual === null && c.high === null) || c.low === undefined ? "–" : money(c.low) + " · " + money(c.usual) + " · " + money(c.high);
  const catRows = cats.map(c => "<tr><td>" + esc(className(c)) + '</td><td class="r">' + count(c.auctions) + '</td><td class="r">' + money(c.avg) +
    '</td><td class="r meta">' + band(c) + '</td><td class="r">' + count(c.volume_24h) + "</td></tr>").join("");
  const salesRows = sales.map(s => "<tr><td>" + qualityName(s.name || "#" + s.item, s.quality) + '</td><td class="r">' + num(s.count) +
    '</td><td class="r">' + money(s.gold) + "</td></tr>").join("");
  // Ten rows, like the best sellers beside it (the user, 05/12: the long list left a gap on the left); the tile counts them all.
  const craftRows = crafts.slice(0, 10).map(c => "<tr><td>" + qualityName(c.name || "#" + c.item, c.quality) + '<div class="meta">' + esc((PROFESSIONS[c.skill] || [c.skill, c.skill])[lang === "fr" ? 1 : 0]) +
    '</div></td><td class="r">' + num(c.count) + '</td><td class="r">' + money(c.profit) + "</td></tr>").join("");
  const orderRows = orders.map(o => "<tr><td>" + qualityName(o.name || "#" + o.item, o.quality) + '<div class="meta">' + esc(w.by) + " " + esc(o.bot) + " · " +
    esc(w.forWhom) + " " + esc(o.buyer) + '</div></td><td class="r">' + (o.state === "refused" && !o.price ? "–" : money(o.price)) + '</td><td class="order-' + esc(o.state) + '">' + esc(w.orderState[o.state] || o.state) +
    '</td><td class="r meta">' + esc(ago(o.at)) + "</td></tr>").join("");
  const refused = orders.filter(o => o.state === "refused").length;
  const smeltRows = (d.smelt_24h || []).map(r => "<tr><td>" + qualityName(r.name || "#" + r.item, r.quality) + '</td><td class="r">' + count(r.count) + "</td></tr>").join("");
  const deRow = (r, from) => "<tr><td>" + qualityName(r.name || "#" + r.item, r.quality) + (r.from ? '<div class="meta">' + esc(from(num(r.from))) + "</div>" : "") +
    '</td><td class="r">' + count(r.count) + "</td></tr>";
  const deRows = (d.disenchant_24h || []).map(r => deRow(r, w.fromItems)).concat((d.prospect_24h || []).map(r => deRow(r, w.fromOre))).join("");
  const pairs = rows => '<div class="scroll"><table><tbody>' + rows.map(p => "<tr><td>" + esc(p[0]) + '</td><td class="r">' + p[1] + "</td></tr>").join("") + "</tbody></table></div>";
  const c = d.clock, a = d.ahbot_24h;
  const clockHtml = !c ? '<p class="empty">' + esc(w.soon) + "</p>" : '<p class="meta">' + esc(c.enabled ? w.clockOn : w.clockOff) + "</p>" +
    pairs([[w.offlineAdded, c.offline_added_s == null ? "–" : duration(c.offline_added_s / 60) + " h"], [w.resumed, count(c.resumed)], [w.soldClock, count(c.sold_24h)],
      [w.expired, count(c.expired_24h)], [w.relisted, count(c.relisted_24h)]]);
  const ahHtml = !a ? '<p class="empty">' + esc(w.soon) + "</p>" :
    pairs([[w.listed, count(a.listed)], [w.bought, count(a.bought)], [w.goldIn, money(a.gold_in)], [w.goldOut, money(a.gold_out)]]);
  const table = (head, rows, why) => rows ? '<div class="scroll"><table><thead><tr>' + head + "</tr></thead><tbody>" + rows + "</tbody></table></div>"
    : '<p class="empty">' + esc(why) + "</p>";
  // CoA Economy 3.1 says which features are on ("features"): "needs …" only for one that is off; a 3.0 file keeps the old text.
  const f = d.features, why = (key, option) => f && typeof f[key] === "boolean" && f[key] ? w.nothing24 : w.needs(option);
  const share = d.gold_bots !== null && d.gold_bots !== undefined && d.gold_circulating ? Math.round(d.gold_bots / d.gold_circulating * 100) + " %" : "";
  body.innerHTML = topicError(d) + vivantFigures([[w.auctions, count(d.auctions), ""],
    [w.goldAll, money(d.gold_circulating), d.gold_circulating === null ? w.goldWait : ""], [w.goldBots, money(d.gold_bots), share],
    [w.sold24, count(sold), sold === null ? why("market", "Market.Enable") : ""], [w.crafted24, num(crafted), ""],
    [w.ordersTile, num(orders.length), refused ? w.refusedN(refused) : ""]]) +
    '<section class="card"><h2>' + esc(w.categories) + "</h2>" + table("<th>" + esc(w.cat) + '</th><th class="r">' + esc(w.auctions) + '</th><th class="r">' +
      esc(w.avg) + '</th><th class="r">' + esc(w.band) + '</th><th class="r">' + esc(w.volume) + "</th>", catRows, w.noAuction) + "</section>" +
    '<div class="grid two"><section class="card"><h2>' + esc(w.topSales) + "</h2>" + table("<th>" + esc(w.item) + '</th><th class="r">' + esc(w.qty) +
      '</th><th class="r">' + esc(w.gold) + "</th>", salesRows, why("market", "Market.Enable")) + "</section>" +
    '<section class="card"><h2>' + esc(w.crafts) + "</h2>" + table("<th>" + esc(w.item) + '</th><th class="r">' + esc(w.qty) + '</th><th class="r">' +
      esc(w.profit) + "</th>", craftRows, why("artisans", "Artisans")) + "</section></div>" +
    '<div class="grid two"><section class="card"><h2>' + esc(w.orders) + "</h2>" + table("<th>" + esc(w.item) + '</th><th class="r">' + esc(w.gold) +
      "</th><th></th><th></th>", orderRows, why("craft_orders", "CraftOrders")) + "</section>" +
    '<section class="card"><h2>' + esc(w.auctionsWeek) + '</h2><div class="chart" id="vvAh"></div></section></div>' +
    buysCard(w) +
    '<section class="card"><h2>' + esc(w.goldDays) + '</h2><div class="chart" id="vvGoldDays"></div></section>' +
    fold("eco", w.details, '<div class="grid two"><section class="card"><h2>' + esc(w.smelt) + "</h2>" + (d.smelt_24h == null ? '<p class="empty">' + esc(w.soon) + "</p>" :
      table("<th>" + esc(w.item) + '</th><th class="r">' + esc(w.qty) + "</th>", smeltRows, w.needs("Materials"))) + "</section>" +
    '<section class="card"><h2>' + esc(w.disenchant) + "</h2>" + (d.disenchant_24h == null ? '<p class="empty">' + esc(w.soon) + "</p>" :
      table("<th>" + esc(w.item) + '</th><th class="r">' + esc(w.qty) + "</th>", deRows, w.needs("Materials"))) + "</section></div>" +
    '<div class="grid two"><section class="card"><h2>' + esc(w.clock) + "</h2>" + clockHtml + "</section>" +
    '<section class="card"><h2>' + esc(w.ahbot) + "</h2>" + ahHtml + "</section></div>", true);
  lineChart(document.getElementById("vvAh"), d.history || [], { value: p => p.auctions, label: w.auctionsWeek, unit: "" });
  dayLines(document.getElementById("vvGoldDays"), w, (VIVANT.gear || {}).days, [{ name: w.botsGold, colour: "var(--gold)",
    get: p => p.gold === undefined || p.gold === null ? null : Math.round(p.gold / 10000) }], w.goldDays + " (g)", 30);
}

// Dungeon Clear's finished runs (runs.jsonl lines: camelCase, times in ms), newest first.
function lastRunsCard(w, runs) {
  const label = r => esc(r.dungeonName || r.dungeon) + (r.difficulty ? ' <span class="meta">' + esc(w.difficulty[r.difficulty] || "") + "</span>" : "");
  const rows = runs.map(r => "<tr><td>" + label(r) + '<div class="meta">' + esc([...new Set((r.comp || []).map(c => c.name).concat(r.players || []))].join(", ")) +
    (r.parts > 1 ? " · " + esc(w.parts(r.parts)) : "") + "</div></td><td>" + esc(w.result[r.result] || r.result) + ' <span class="meta">' + r.bossesKilled + "/" + r.bossesTotal +
    ((r.skipped || []).length ? ' · <span title="' + esc(r.skipped.map(b => (b.name || "?") + (w.skippedWhy[b.why] ? " (" + w.skippedWhy[b.why] + ")" : "")).join(", ")) + '">' + esc(w.bossSkipped(r.skipped.length)) + "</span>" : "") + '</span></td><td class="r">' + duration(r.durationS) + '</td><td class="r">' + (r.wipes || 0) + '</td><td class="r meta">' + esc(ago(r.endedAtMs / 1000)) + "</td></tr>").join("");
  return '<section class="card"><h2>' + esc(w.lastRuns) + '</h2><div class="scroll"><table><tbody>' + rows + "</tbody></table></div></section>";
}

const TIER_INDEX = { heroic: 1, mythic: 2 };   // a simulated dungeon's tier -> w.difficulty

// The random bots' equipment (webapp/gear.py: the database, once an hour), by band of 10 levels, and its daily curve.
function vivantEquipment(body, w) {
  const g = VIVANT.gear || {};
  const bands = g.bands || [];
  const head = '<section class="card"><h2>' + esc(w.gearTitle) + "</h2>";
  if (!g.at) {
    body.innerHTML = head + '<p class="empty">' + esc(g.error ? w.gearFail(serverSays(g.error)) : w.gearFirst) + "</p></section>";
    return;
  }
  const sum = (key, weight) => bands.reduce((n, b) => n + (b[key] || 0) * (weight ? b[weight] || 0 : 1), 0);
  const bots = sum("bots"), items = sum("items");
  const avg = (key, weight) => { const total = sum(weight); return total ? sum(key, weight) / total : null; };
  const dec = v => v === null || v === undefined ? "–" : one(v), pct = v => v === null || v === undefined ? "–" : one(v) + " %";
  const qualityBar = q => {
    const total = Object.values(q || {}).reduce((a, b) => a + b, 0) || 1;
    return '<div class="qbar">' + Object.keys(q || {}).sort().map(k => '<i style="width:' + (q[k] / total * 100) + "%;background:" + (QUALITY_COLORS[k] || "#888") +
      '" title="' + esc((w.qualityNames[k] || k) + " : " + num(q[k]) + " (" + Math.round(q[k] / total * 100) + " %)") + '"></i>').join("") + "</div>";
  };
  const rows = bands.map(b => "<tr><td>" + (b.from === b.to ? b.from : b.from + "-" + b.to) + '</td><td class="r">' + num(b.bots) + '</td><td class="r">' + dec(b.level) +
    '</td><td class="r">' + dec(b.ilvl) + '</td><td class="r">' + pct(b.empty) + "</td><td>" + qualityBar(b.quality) + '</td><td class="r">' + pct(b.self) +
    '</td><td class="r">' + pct(b.other) + '</td><td class="r">' + pct(b.ench) + "</td></tr>").join("");
  body.innerHTML = vivantFigures([
    [w.gearBots, num(bots), w.gearAt(ago(g.at))],
    [w.gearIlvl, items ? dec(avg("ilvl", "items")) : "–", ""],
    [w.gearEmpty, pct(avg("empty", "bots")), ""],
    [w.gearSelf, pct(avg("self", "items")), ""],
    [w.gearOther, pct(avg("other", "items")), ""],
    [w.gearEnch, pct(avg("ench", "items")), ""]]) +
    head + (rows ? '<div class="scroll"><table><thead><tr>' + w.gearHead.map((h, i) => "<th" + (i && i !== 5 ? ' class="r"' : "") + ">" + esc(h) + "</th>").join("") +
      "</tr></thead><tbody>" + rows + "</tbody></table></div>" : '<p class="empty">' + esc(w.gearNone) + "</p>") +
    '<p class="meta">' + esc(w.gearNote) + "</p>" + (g.error ? '<p class="meta bad-text">' + esc(w.gearFail(serverSays(g.error))) + "</p>" : "") + "</section>" +
    '<section class="card"><h2>' + esc(w.gearCurve) + '</h2><div class="tabs" role="tablist">' + Object.keys(w.gearMetric).map(k =>
      '<button type="button" data-gmetric="' + k + '" aria-selected="' + (k === GEAR_METRIC) + '">' + esc(w.gearMetric[k]) + "</button>").join("") +
    '</div><div class="chart" id="vvGear"></div></section>';
  gearChart(w, g.days || []);
}

let GEAR_METRIC = "ilvl";
// The bands of levels, the same on every page: 1-9, 10-19 ... 50-59, and 60 alone.
const bandName = k => k < 1 ? "1-9" : k > 5 ? "60" : k * 10 + "-" + (k * 10 + 9);
function gearChart(w, days) {
  // Before 3.7.0 the last band was 51-60: a line of its own (key 5.5), never joined to 50-59 or to 60. The others were one level
  // higher (1-10, 11-20...), close enough to go on in the same line.
  const key = (d, b) => !(d.spread && "to19" in d.spread) && b.band >= 5 ? 5.5 : b.band;
  const keys = [...new Set(days.flatMap(d => (d.bands || []).map(b => key(d, b))))].sort((a, b) => a - b);
  dayLines(document.getElementById("vvGear"), w, days, keys.map(k => ({
    name: k === 5.5 ? "51-60" : bandName(k), colour: k === 5.5 ? "#6c7d90" : "hsl(" + (40 + k * 40) + ", 70%, 60%)",
    get: d => { const b = (d.bands || []).find(e => key(d, e) === k); return b ? b[GEAR_METRIC] : null; } })), w.gearMetric[GEAR_METRIC]);
}
document.addEventListener("click", event => {
  const pill = event.target.closest("[data-gmetric]");
  if (!pill) return;
  GEAR_METRIC = pill.dataset.gmetric;
  renderVivant();
});

// Where the i-th daily point stands between the first and the last (0 to 1), by its date: a day without a point leaves a gap.
function dayPlace(days) {
  const time = i => Date.parse(days[i].day + "T00:00:00Z"), first = time(0), whole = time(days.length - 1) - first;
  return i => whole > 0 ? (time(i) - first) / whole : 0;
}

// The bots by level over time, stacked: the user's question is whether the low levels go away. The days before 3.7.0 only
// have bands of ten levels (bands[].band 4 and more: 41 to 60 together).
const SPREAD_KEYS = ["to19", "to39", "to59", "cap"], SPREAD_COLORS = { to19: "#d3e5f5", to39: "#86b5dd", to59: "#4377ab", cap: "var(--gold)", merged: "#6c7d90" };
function spreadOf(day) {
  // to20, to40: the first trials of 3.7.0, one level higher: such a day reads as one before the split.
  if (day.spread && !("to20" in day.spread)) return { day: day.day, split: true, to19: day.spread.to19 || 0, to39: day.spread.to39 || 0, to59: day.spread.to59 || 0, cap: day.spread.cap || 0 };
  const sum = (from, to) => (day.bands || []).filter(b => b.band >= from && b.band <= to).reduce((n, b) => n + (b.bots || 0), 0);
  return { day: day.day, split: false, to19: sum(0, 1), to39: sum(2, 3), to59: sum(4, 9), cap: 0 };
}

// The day in one sentence at the top of Living world (the user, 23/12: "assez light"), from figures the page has already.
function daySentence(w) {
  const g = VIVANT.groups || {}, day = g.day || {}, gear = VIVANT.gear || {};
  const runs = ((day.real || {}).runs || 0) + ((day.sim || {}).runs || 0);
  const games = (gear.bgToday || 0) + ((day.bg || {}).matches || 0);
  const raids = ((g.raids || {}).raids || []).filter(r => r.tonight && r.name).map(r => r.name);
  const days = (gear.days || []).filter(p => p.spread), last = days[days.length - 1], before = days[days.length - 2];
  // Only from yesterday's survey to today's: over a gap it would not be the day's.
  const near = last && before && new Date(last.day) - new Date(before.day) === 864e5 && dayPlaceToday(last.day);
  const top = near ? last.spread.cap - before.spread.cap : 0;
  const parts = [runs ? w.dayRuns(num(runs), runs) : "", raids.length ? w.dayRaid(raids.join(", ")) : "", games ? w.dayBg(num(games), games) : "", top > 0 ? w.dayTop(num(top), top) : ""].filter(Boolean);
  return parts.length ? '<p class="meta day-sentence" style="font-size:14px;margin:0 0 14px"><strong>' + esc(w.dayHead) + "</strong> " + esc(parts.join(", ")) + ".</p>" : "";
}
function dayPlaceToday(day) {
  const n = new Date();
  return day === n.getFullYear() + "-" + String(n.getMonth() + 1).padStart(2, "0") + "-" + String(n.getDate()).padStart(2, "0");
}

// The random bots inside an arena now and their share of those online (world.json "everyone"), and the server's goal when its
// playerbots.conf gives one (CoA Bots 3.7). Nothing without the count.
function arenaLine(w, data) {
  const ev = (data.world || {}).everyone, total = ((ev || {}).total || {}).bots, goal = data.arenaGoal;
  if (!ev || !ev.places || !total) return "";
  const n = (ev.places.arena || {}).bots || 0, dec = one;
  return '<p class="meta">' + esc(w.arenaNow(num(n), dec(n / total * 100)) + (goal ? " " + w.arenaGoal(goal.pct ? dec(goal.pct) : "0", goal.max60 ? dec(goal.max60) : 0) : "")) + "</p>";
}
// The PvP page shows it too: it reads Living world's figures once a minute at most.
let ARENA_AT = 0;
async function pvpArenaNow() {
  if (Date.now() - ARENA_AT > 60000 && !(VIVANT && VIVANT.world && PAGE === "vivant")) {
    ARENA_AT = Date.now();
    const data = await getJson(VIVANT_API || realmFile("vivant.json")).catch(() => null);
    if (data && data.world) VIVANT = data;
  }
  const host = document.getElementById("pvpArenaNow");
  const line = host && VIVANT ? arenaLine(VW(), VIVANT) : "";
  if (host) host.innerHTML = line && '<section class="card">' + line + "</section>";
}

// CoA World's own count, every hour: the bots by level, online and in reserve, and the characters made anew. No card without it.
function peopleCard(w, p) {
  if (!p || !(p.bands || []).length) return "";
  const rows = p.bands.map((b, i) => "<tr><td>" + (p.bands[i + 1] ? b.from + "-" + (p.bands[i + 1].from - 1) : b.from + (b.from < 60 ? "+" : "")) + '</td><td class="r">' + num(b.online) +
    '</td><td class="r">' + num(b.offline) + "</td></tr>").join("");
  return '<section class="card"><h2>' + esc(w.people) + '</h2><p class="meta">' + esc(w.peopleMade(num(p.made), p.madeDay == null ? null : num(p.madeDay)) + (p.recycled ? " · " + w.peopleRecycled(num(p.recycled), num(p.recycledDay || 0)) : "") + (p.protected ? " · " + w.peopleProtected(num(p.protected)) : "") + " · " + w.countedAgo(ago(p.at))) +
    '</p><div class="scroll"><table><thead><tr><th>' + esc(w.band) + '</th><th class="r">' + esc(w.peopleOn) + '</th><th class="r">' + esc(w.peopleOff) + "</th></tr></thead><tbody>" + rows + "</tbody></table></div></section>";
}

function spreadCard(w, all) {
  const days = (all || []).map(spreadOf).filter(d => d.to19 + d.to39 + d.to59 + d.cap);
  if (!days.length) return "";
  const total = d => d.to19 + d.to39 + d.to59 + d.cap, last = days[days.length - 1];
  const share = (n, d) => Math.round(n / Math.max(1, total(d)) * 1000) / 10;
  const label = (d, k) => d.split ? w.spreadGroups[k] : k === "to59" ? w.spreadMerged : w.spreadOld[k];
  const keys = d => SPREAD_KEYS.filter(k => k !== "cap" || d.split);
  // Against the point of a week ago, or the nearest before it, else the oldest; among the days with the same bands only.
  const ms = d => Date.parse(d.day + "T00:00:00Z"), like = days.filter(d => d.split === last.split && d !== last);
  const then = like.filter(d => ms(last) - ms(d) >= 7 * 864e5).pop() || like[0];
  const figures = vivantFigures(keys(last).map(k => [label(last, k), num(last[k]), w.spreadShare(share(last[k], last)) +
    (then ? " · " + w.spreadWeek(last[k] - then[k], Math.round((ms(last) - ms(then)) / 864e5)) : "")]));
  const low = share(last.to19, last);
  const head = '<section class="card"><h2>' + esc(w.spreadTitle) + '</h2><p class="meta">' + esc(w.spreadHelp) + "</p>" + figures +
    (low < 5 ? '<p class="meta"><strong>' + esc(w.spreadLow(low)) + "</strong></p>" : "");
  if (days.length < 2) return head + '<p class="empty">' + esc(w.gearCurveWait) + "</p></section>";
  const W0 = 640, H0 = 220, L = 40, R = 8, T = 8, B = 22, hi = Math.max(...days.map(total)), at = dayPlace(days);
  const x = i => L + (W0 - L - R) * at(i), y = v => T + (H0 - T - B) * (1 - v / hi);
  const split = days.findIndex(d => d.split);
  // One point a day: its place and the top of each layer. 41-60 gives way to 40-59 and 60 halfway to the first day that has them,
  // so that this day shows its own colours at once.
  const pts = days.map((d, i) => ({ x: x(i), none: 0, to19: d.to19, to39: d.to19 + d.to39, to59: d.to19 + d.to39 + d.to59, all: total(d) }));
  if (split > 0) {
    const a = pts[split - 1], b = pts[split], mid = {};
    for (const k of Object.keys(a)) mid[k] = (a[k] + b[k]) / 2;
    mid.to59 = mid.to39 + (mid.all - mid.to39) * (b.to59 - b.to39) / Math.max(1, b.all - b.to39);
    pts.splice(split, 0, mid);
  }
  const area = (on, low, high, colour) => on.length < 2 ? "" : '<path d="M' + on.map(p => p.x.toFixed(1) + " " + y(p[high]).toFixed(1)).join("L") + "L" +
    on.slice().reverse().map(p => p.x.toFixed(1) + " " + y(p[low]).toFixed(1)).join("L") + 'Z" fill="' + colour + '" stroke="var(--panel, #14161c)" stroke-width="1"/>';
  const told = split < 0 ? [] : pts.slice(split);
  const areas = area(pts, "none", "to19", SPREAD_COLORS.to19) + area(pts, "to19", "to39", SPREAD_COLORS.to39) +
    area(split < 0 ? pts : pts.slice(0, split + 1), "to39", "all", SPREAD_COLORS.merged) +
    area(told, "to39", "to59", SPREAD_COLORS.to59) + area(told, "to59", "all", SPREAD_COLORS.cap);
  const edge = i => i < 0 ? L : i >= days.length - 1 ? W0 - R : (x(i) + x(i + 1)) / 2;
  const hovers = days.map((d, i) => '<rect class="spread-day" x="' + edge(i - 1).toFixed(1) + '" y="' + T + '" width="' + Math.max(1, edge(i) - edge(i - 1)).toFixed(1) + '" height="' + (H0 - T - B) +
    '" fill="transparent"><title>' + esc(d.day + "\n" + keys(d).map(k => label(d, k) + " : " + num(d[k]) + " (" + w.spreadShare(share(d[k], d)) + ")").join("\n")) + "</title></rect>").join("");
  const mixed = split > 0, key = (colour, text) => '<span style="color:' + colour + '">■</span> ' + esc(text);
  return head + '<div class="chart"><svg viewBox="0 0 ' + W0 + " " + H0 + '" role="img" aria-label="' + esc(w.spreadTitle) + '" style="width:100%;height:auto">' +
    [0, hi / 2, hi].map(v => '<line x1="' + L + '" x2="' + (W0 - R) + '" y1="' + y(v) + '" y2="' + y(v) + '" stroke="var(--hairline)"/><text x="' + (L - 4) + '" y="' + (y(v) + 4) +
      '" text-anchor="end" font-size="10" fill="var(--text-muted)">' + num(Math.round(v)) + "</text>").join("") + areas + hovers +
    '<text x="' + L + '" y="' + (H0 - 6) + '" font-size="10" fill="var(--text-muted)">' + esc(days[0].day) + '</text><text x="' + (W0 - R) + '" y="' + (H0 - 6) +
    '" text-anchor="end" font-size="10" fill="var(--text-muted)">' + esc(last.day) + "</text></svg></div>" +
    '<p class="meta">' + keys(last).map(k => key(k === "to59" && !last.split ? SPREAD_COLORS.merged : SPREAD_COLORS[k], label(last, k))).concat(mixed ? [key(SPREAD_COLORS.merged, w.spreadMerged)] : []).join(" &nbsp; ") + "</p>" +
    (mixed ? '<p class="meta">' + esc(w.spreadSplit(days[split].day)) + "</p>" : "") + "</section>";
}

// Curves of the daily points (webapp/gear.py keeps one a day, 90 days): the last `span` days, one line per series.
function dayLines(host, w, days, series, label, span) {
  if (!host) return;
  days = (days || []).slice(-(span || 90));
  const has = v => v !== null && v !== undefined && !Number.isNaN(v);
  const vals = days.flatMap(d => series.map(s => s.get(d)).filter(has));
  if (days.length < 2 || !vals.length) { host.innerHTML = '<p class="empty">' + esc(w.gearCurveWait) + "</p>"; return; }
  const W0 = 640, H0 = 200, L = 40, R = 8, T = 8, B = 22;
  const lo = Math.max(0, Math.min(...vals) - 1), hi = Math.max(...vals) + 1;
  const at = dayPlace(days), x = i => L + (W0 - L - R) * at(i), y = v => T + (H0 - T - B) * (1 - (v - lo) / Math.max(1, hi - lo));
  const path = s => { let pen = "M"; return days.map((d, i) => { const v = s.get(d); if (!has(v)) { pen = "M"; return ""; } const p = pen + x(i).toFixed(1) + " " + y(v).toFixed(1); pen = "L"; return p; }).join(" "); };
  const tick = v => Math.round(v * 10) / 10;
  host.innerHTML = '<svg viewBox="0 0 ' + W0 + " " + H0 + '" role="img" aria-label="' + esc(label || "") + '" style="width:100%;height:auto">' +
    [lo, (lo + hi) / 2, hi].map(v => '<line x1="' + L + '" x2="' + (W0 - R) + '" y1="' + y(v) + '" y2="' + y(v) + '" stroke="var(--hairline)"/><text x="' + (L - 4) +
      '" y="' + (y(v) + 4) + '" text-anchor="end" font-size="10" fill="var(--text-muted)">' + tick(v) + "</text>").join("") +
    series.map(s => '<path d="' + path(s) + '" fill="none" stroke="' + s.colour + '" stroke-width="2"/>').join("") +
    days.map((d, i) => series.map(s => has(s.get(d)) ? '<circle cx="' + x(i).toFixed(1) + '" cy="' + y(s.get(d)).toFixed(1) + '" r="2.5" fill="' + s.colour + '"><title>' +
      esc(d.day + " · " + s.name + " : " + tick(s.get(d))) + "</title></circle>" : "").join("")).join("") +
    '<text x="' + L + '" y="' + (H0 - 6) + '" font-size="10" fill="var(--text-muted)">' + esc(days[0].day) + '</text><text x="' + (W0 - R) + '" y="' + (H0 - 6) +
    '" text-anchor="end" font-size="10" fill="var(--text-muted)">' + esc(days[days.length - 1].day) + "</text></svg>" +
    (series.length > 1 ? '<p class="meta">' + series.map(s => '<span style="color:' + s.colour + '">■</span> ' + esc(s.name)).join(" &nbsp; ") + "</p>" : "");
}

function vivantGroups(body, w) {
  // Three writers: CoA SquidBot's real instance runs (world.json "groups", null before the first run),
  // CoA World's simulated dungeons and battlegrounds (monde.json, null when off), Dungeon Clear's finished runs (runs.jsonl).
  const d = VIVANT.groups || {};
  const real = d.real, sim = d.sim, bg = d.bg, dc = d.dc || [];
  // "day": the whole day, the counts before a restart of the world included (webapp/runs.py).
  const day = d.day || {}, whole = (part, kept) => Object.assign({}, part && part.today, kept);
  const rt = whole(real, day.real), st = whole(sim, day.sim), bt = whole(bg, day.bg);
  const fake = (VIVANT.demo || []).includes("groups") ? '<div class="banner">' + esc(w.demoTab) + "</div>" : "";
  const hhmm = t => new Date(t * 1000).toLocaleTimeString([], { hour: "2-digit", minute: "2-digit" });
  const note = text => '<p class="empty">' + esc(text) + "</p>";
  const table = (head, rows) => '<div class="scroll"><table>' + (head ? "<thead><tr>" + head + "</tr></thead>" : "") + "<tbody>" + rows + "</tbody></table></div>";
  const name = r => esc(r.dungeonName || bgName(w, r.bgName) || "#" + (r.map || r.dungeon || r.bg)) +
    // gear60 (CoA Bots 3.4.2): a simulated run's "tier", normal (not shown), heroic or mythic; absent before
    (r.difficulty || TIER_INDEX[r.tier] ? ' <span class="meta">' + esc(w.difficulty[r.difficulty || TIER_INDEX[r.tier]] || "") + "</span>" : "") + (r.kind === "raid" ? ' <span class="meta">raid</span>' : "");
  const who = r => w.split(num(r.players || 0), num(r.alts || 0), num(r.bots || 0));
  const progress = (k, t) => t ? '<div class="bar" title="' + k + "/" + t + '"><i style="width:' + (k / Math.max(1, t) * 100) + '%"></i></div><div class="meta">' +
    k + "/" + t + " " + esc(w.bosses) + "</div>" : '<div class="meta">' + num(k) + " " + esc(w.bosses) + "</div>";
  const realRunning = real ? (real.running || []).map(r => '<div class="zone-row"><div><strong>' + name(r) + '</strong><div class="meta">' + esc(who(r)) +
    (r.leader ? " · " + esc(w.leader) + " " + esc(r.leader) : "") + " · " + esc(w.started) + " " + esc(ago(r.startedAt)) +
    (r.wipes ? " · " + r.wipes + " " + esc(w.wipes.toLowerCase()) : "") + "</div></div>" + progress(r.bossesKilled || 0, r.bossesTotal) + "</div>").join("") : "";
  const simRunning = sim ? (sim.running || []).map(r => '<div class="zone-row"><div><strong>' + name(r) + '</strong><div class="meta">' +
    esc([w.faction[r.faction] || r.faction, r.level ? w.level + " " + r.level : "", r.bots + " bots", w.phase[r.phase] || r.phase,
      r.endsAt ? w.ends + " " + hhmm(r.endsAt) : ""].filter(Boolean).join(" · ")) + '</div></div><div class="meta">' + (r.bosses ? num(r.bosses) + " " + esc(w.bosses) : "") +
    "</div></div>").join("") : "";
  const bgRunning = bg ? (bg.running || []).map(r => '<div class="zone-row"><div><strong>' + name(r) + '</strong><div class="meta">' +
    esc([r.levelMin ? w.bgBracket + " " + r.levelMin + "-" + r.levelMax : "", w.alliance + " " + num(r.alliance || 0) + " · " + w.horde + " " + num(r.horde || 0),
      w.phase[r.phase] || r.phase, r.endsAt ? w.ends + " " + hhmm(r.endsAt) : ""].filter(Boolean).join(" · ")) + "</div></div></div>").join("") : "";
  // Most old dungeons count no boss: their runs can never be "cleared", which is not a 0; nor is a dungeon with simulated runs only.
  const cleared = b => (b.judged === 0 ? "–" : num(b.cleared || 0));
  const byRows = (day.byDungeon || []).map(b => "<tr><td>" + name(b) + '</td><td class="r">' + num(b.runs) + '</td><td class="r">' + cleared(b) +
    '</td><td class="r">' + num(b.wipes) + '</td><td class="r">' + (b.medianS ? duration(b.medianS) : "–") + '</td><td class="r">' + (b.bestS ? duration(b.bestS) : "–") + '</td><td class="r">' + num(b.sim) + "</td></tr>").join("");
  // A finished run carries its group's average level (CoA Bots 3.3): the day's runs by band of 10 levels.
  const bands = day.byBand || [];
  const bandRows = bands.map(b => "<tr><td>" + bandName(b.band) + '</td><td class="r">' + num(b.runs) +
    '</td><td class="r">' + cleared(b) + '</td><td class="r">' + num(b.wipes) + '</td><td class="r">' + num(b.sim) + "</td></tr>").join("");
  const realLast = real ? (real.last || []).filter(r => r.endedAt > r.startedAt || r.bossesKilled || r.wipes).map(r => "<tr><td>" + name(r) + '<div class="meta">' + esc(who(r)) + "</div></td><td>" + esc(w.result[r.result === "left" && !r.bossesTotal && r.bossesKilled ? "ended" : r.result] || r.result) +
    // A wing cleared: the total is the whole map's, "cleared 3/8" would look wrong.
    ' <span class="meta">' + (r.result === "clear" || !r.bossesTotal ? "· " + num(r.bossesKilled || 0) + " " + esc(w.bosses) : num(r.bossesKilled || 0) + "/" + r.bossesTotal) + '</span></td><td class="r">' +
    (r.endedAt && r.startedAt ? duration(r.endedAt - r.startedAt) : "–") + '</td><td class="r">' + num(r.wipes || 0) + '</td><td class="r meta">' + esc(ago(r.endedAt)) + "</td></tr>").join("") : "";
  const simLast = sim ? (sim.last || []).map(r => "<tr><td>" + name(r) + '<div class="meta">' + num(r.bots) + ' bots</div></td><td class="r">' + num(r.bossesKilled || 0) + " " +
    esc(w.bosses) + '</td><td class="r">' + duration(r.durationS || 0) + '</td><td class="r meta">' + esc(ago(r.at)) + "</td></tr>").join("") : "";
  const bgLast = bg ? (bg.last || []).map(r => "<tr><td>" + name(r) + '<div class="meta">' + num(r.bots) + " bots" + (r.levelMin ? " · " + w.bgBracket + " " + r.levelMin + "-" + r.levelMax : "") +
    "</div></td><td>" + esc(r.winner ? w.won(r.winner === "alliance" ? w.alliance : w.horde) : "–") + '</td><td class="r">' + duration(r.durationS || 0) + '</td><td class="r">' +
    num(r.honor || 0) + " " + esc(w.honor) + '</td><td class="r meta">' + esc(ago(r.at)) + "</td></tr>").join("") : "";
  const ev = VIVANT.world && VIVANT.world.everyone && VIVANT.world.everyone.places;
  const all = m => (m ? (m.players || 0) + (m.alts || 0) + (m.bots || 0) : 0);
  const inReal = ev ? all(ev.dungeon) + all(ev.raid) : real ? (real.running || []).reduce((n, r) => n + (r.players || 0) + (r.alts || 0) + (r.bots || 0), 0) : null;
  const inSim = sim ? (sim.running || []).reduce((n, r) => n + (r.bots || 0), 0) : 0;
  const realOff = !d.worldOn ? missingText(w, "world") : !real ? w.noRealRun : "";
  const simOff = !d.mondeOn ? missingText(w, "monde") : !sim ? w.simOff : "";
  // Real battlegrounds (BgSim stays off in the pack, the user 09/11): everyone's zones, else the random bots' zones.
  const evZones = VIVANT.world && VIVANT.world.everyone && VIVANT.world.everyone.zones;
  const bgZones = (evZones || (VIVANT.world || {}).zones || []).filter(z => z.pvp ?? BG_MAPS.has(z.map));
  // The world lists its 40 busiest zones: whoever is in a battleground outside the list is still said.
  const inBg = ev ? ["battleground", "arena"].map(k => [k, all(ev[k]) - (k === "battleground" ? bgZones.reduce((n, z) => n + all(z), 0) : 0)]).filter(x => x[1] > 0) : [];
  const realBg = (bgZones.length && inBg.length ? [] : inBg).map(x => '<div class="zone-row"><div><strong>' + esc(w.place[x[0]]) + '</strong></div><div class="meta">' + num(x[1]) + "</div></div>").join("") + bgZones.map(z => '<div class="zone-row"><div><strong>' + esc(bgName(w, z.name) || "#" + z.zone) + '</strong><div class="meta">' +
    esc(evZones ? who(z) : num(z.bots) + " bots") + '</div></div><div class="meta">' + num(evZones ? all(z) : z.bots) + "</div></div>").join("");
  const sinceFoot = t => t ? w.sinceAt(hhmm(t)) : "";
  // CoA Bots 3.6.0: the evening raids' raiders of this week by side and the level 60 runs of the day (counts, no name); null before.
  const rs = d.raids && (d.raids.runs60 || (d.raids.raids || []).length) ? d.raids : null;
  const dayName = at => at.toLocaleDateString(lang === "fr" ? "fr-FR" : "en-GB", { weekday: "short" });
  const raidRows = rs ? (rs.raids || []).map(r => "<tr><td>" + esc(r.name || "#" + r.map) + '<div class="meta">' +
    esc([r.tonight ? w.raidTonight : r.last ? w.raidLast(r.last) : "",
      r.groups ? w.raidGroups(num(r.groups.alliance || 0), num(r.groups.horde || 0)) : "",
      (r.nights || []).length > 1 ? w.raidNights(r.nights.map(d => dayName(new Date(d + "T12:00:00"))).join(", ")) : "",
      // 5 January 2026 is a Monday: day 0 of the plan.
      r.days ? w.raidDays(r.days.length === 7 ? w.raidDaily : r.days.map(d => dayName(new Date(2026, 0, 5 + d, 12))).join(", "), rs.hour == null ? "" : ", " + rs.hour + ":00") : ""].filter(Boolean).join(" · ")) + '</div></td><td class="r">' + '<span style="color:var(--alliance)">' + num(r.alliance) +
    '</span> · <span style="color:var(--horde)">' + num(r.horde) + "</span></td></tr>").join("") : "";
  const raidsCard = rs ? '<section class="card"><h2>' + esc(w.raidsTitle) + "</h2>" + (raidRows ? table("<th></th><th class=\"r\">Alliance · Horde</th>", raidRows) : note(w.raidsNone)) + "</section>" : "";
  body.innerHTML = fake + vivantFigures([
    [w.runsToday, real || sim ? num((rt.runs || 0) + (st.runs || 0)) : "–", sim ? w.realSim(num(rt.runs || 0), (st.atLeast ? "≥ " : "") + num(st.runs || 0)) : sinceFoot(rt.since)],
    [w.cleared, real ? cleared(rt) : "–", !real || !rt.runs ? "" : rt.judged === 0 ? w.clearNone : rt.judged ? w.clearOf(num(rt.judged)) : ""],
    [w.wipes, real ? num(rt.wipes || 0) : "–", w.realOnly],
    [w.bossKills, real || sim ? num((rt.bossKills || 0) + (st.bossKills || 0)) : "–", sim ? w.realSim(num(rt.bossKills || 0), num(st.bossKills || 0)) : ""],
    [w.running, num((real ? (real.running || []).length : 0) + (sim ? (sim.running || []).length : 0)), ""],
    [w.busy, inReal === null && !sim ? "–" : num((inReal || 0) + inSim), sim ? w.realSim(num(inReal || 0), num(inSim)) : ""]]) +
    '<div class="grid two"><section class="card"><h2>' + esc(w.realNow) + "</h2>" + (realOff ? note(realOff) : realRunning || note(w.noRun)) + "</section>" +
    '<section class="card"><h2>' + esc(w.simNow) + "</h2>" + (simOff ? note(simOff) : simRunning || note(w.noSim)) +
      (sim && st.items ? '<p class="meta">' + esc(w.simItems(num(st.items))) + "</p>" : "") +
      (rs && rs.runs60 ? '<p class="meta">' + esc(w.runs60(num(rs.runs60["1"] || 0), num(rs.runs60["2"] || 0), num(rs.runs60["3"] || 0))) + "</p>" : "") + "</section></div>" +
    raidsCard +
    (byRows ? '<section class="card"><h2>' + esc(w.perDungeon) + '</h2><p class="meta">' + esc(w.clearHelp) + "</p>" + table("<th>" + esc(w.dungeon) + '</th><th class="r">' + esc(w.runs) + '</th><th class="r">' +
      esc(w.cleared) + '</th><th class="r">' + esc(w.wipes) + '</th><th class="r">' + esc(w.median) + '</th><th class="r">' + esc(w.best) + '</th><th class="r">' + esc(w.bgSimTitle) + "</th>", byRows) + "</section>" : "") +
    (bandRows ? '<section class="card"><h2>' + esc(w.byBand(...bands.reduce((n, b) => [n[0] + b.runs, n[1] + b.sim], [0, 0]))) + "</h2>" + table("<th>" + esc(w.band) + '</th><th class="r">' + esc(w.runs) + '</th><th class="r">' +
      esc(w.cleared) + '</th><th class="r">' + esc(w.wipes) + '</th><th class="r">' + esc(w.bgSimTitle) + "</th>", bandRows) + "</section>" : "") +
    '<div class="grid two"><section class="card"><h2>' + esc(w.lastReal) + "</h2>" + (realLast ? table("", realLast) : note(realOff || w.noRealRun)) + "</section>" +
    '<section class="card"><h2>' + esc(w.lastSim) + "</h2>" + (simLast ? table("", simLast) : note(simOff || w.noSim)) + "</section></div>" +
    '<section class="card"><h2>' + esc(w.bgNow) + "</h2>" + (realBg || note(w.noRealBg)) + arenaLine(w, VIVANT) +
      (!bg ? '<p class="meta">' + esc(w.bgSimOff) + "</p>" : '<h2 class="later">' + esc(w.bgSimTitle) + "</h2>" + (bgRunning || note(w.noBg)) +
        '<p class="meta">' + esc(w.bgToday(num(bt.matches || 0), num(bt.allianceWins || 0), num(bt.hordeWins || 0), num(bt.honor || 0))) + "</p>" +
        ((day.byBg || []).length ? '<p class="meta">' + day.byBg.map(b => esc(bgName(w, b.bgName) || "#" + b.bg) + " " + num(b.matches)).join(" · ") + "</p>" : "") +
        // purchases: after a simulated battleground; shopPurchases (gear60, CoA Bots 3.4.2): the honor rounds, absent before
        (bt.purchases != null || bt.shopPurchases != null ? '<p class="meta">' + esc(w.bgBought(num(bt.purchases || 0), bt.shopPurchases != null ? num(bt.shopPurchases) : null)) + "</p>" : "") +
        (bgLast ? table("", bgLast) : "")) + "</section>" +
    '<section class="card"><h2>' + esc(w.bgDays) + '</h2><div class="chart" id="vvBgDays"></div></section>' +
    (dc.length ? fold("dc", w.dcRuns, lastRunsCard(w, dc).replace(esc(w.lastRuns), esc(w.dcRuns)), true) : "");
  dayLines(document.getElementById("vvBgDays"), w, (VIVANT.gear || {}).days, [{ name: w.bgPlayed, colour: "var(--horde)", get: p => p.bg }], w.bgDays, 30);
}

// Folded cards: a <details> whose open state lives across the page's refreshes (every 15 s).
const FOLDS_OPEN = new Set();
function fold(key, title, html, card) {
  return '<details class="fold' + (card ? " card" : "") + '" data-fold="' + key + '"' + (FOLDS_OPEN.has(key) ? " open" : "") + "><summary>" + esc(title) + "</summary>" + html + "</details>";
}
function restoreFolds(root) {
  root.querySelectorAll("details[data-fold]").forEach(d => d.addEventListener("toggle", () => (d.open ? FOLDS_OPEN.add(d.dataset.fold) : FOLDS_OPEN.delete(d.dataset.fold))));
}

// Capitals (CoA SquidBot's hourly "city squares" line of CoaBots.log): bots freed from the floor or standing still.
function capitalsCard(w) {
  const c = (VIVANT.hourly || {}).capitals;
  const hhmm = t => new Date(t * 1000).toLocaleTimeString([], { hour: "2-digit", minute: "2-digit" });
  if (!c) return '<section class="card"><h2>' + esc(w.capitalsTitle) + '</h2><p class="empty">' + esc(w.capNone) + "</p></section>";
  return '<section class="card"><h2>' + esc(w.capitalsTitle) + '</h2><p class="meta">' + esc(w.hourlyAt(hhmm(c.at))) + (c.off ? " · " + esc(w.capOff) : "") + "</p>" +
    vivantFigures([[w.capFloor, num(c.floor), ""], [w.capStill, num(c.still), ""], [w.capCapped, num(c.capped), ""], [w.capNoArrival, num(c.noArrival), ""]]) +
    (c.zones.length ? '<p class="meta">' + esc(w.capZones) + " : " + esc(c.zones.map(z => z[0] + " " + z[1]).join(", ")) + "</p>" : "") + "</section>";
}

// Auction-house buys (CoA Economy's BuyLog lines of BotLoot.log): the last hour by kind of bot, and the last buys.
function buysCard(w) {
  const b = VIVANT.buys || {}, hourly = b.hourly || {}, rows = b.rows || [];
  const hhmm = t => new Date(t * 1000).toLocaleTimeString([], { hour: "2-digit", minute: "2-digit" });
  const head = '<section class="card"><h2>' + esc(w.buysTitle) + "</h2>";
  if (!Object.keys(hourly).length && !rows.length) return head + '<p class="empty">' + esc(w.buysNone) + "</p></section>";
  const kinds = ["classic", "selfFound"].filter(k => hourly[k]).map(k => {
    const h = hourly[k];
    return '<h3 class="later">' + esc(w.buysKinds[k]) + ' <span class="meta">' + esc(w.hourlyAt(hhmm(h.at))) + "</span></h3>" +
      vivantFigures([[w.buysVisits, num(h.visits), w.buysWhy(num(h.noBudget), num(h.nothing))], [w.buysUpgrades, num(h.upgrades), ""],
        [w.buysBags, num(h.bags), ""], [w.buysSpent, coins(h.spent), ""]]);
  }).join("");
  const list = rows.map(r => "<tr><td>" + qualityName(r.name || "#" + r.item, r.quality) + '<div class="meta">' + esc(r.upgrade ? w.buysUpgrade : w.buysBag) +
    (r.upgrade ? " · " + esc(w.buysGain(r.gain)) : "") + "</div></td><td>" + esc(r.bot) + '<div class="meta">' + esc(w.buysLevel(r.level)) + " · " +
    esc(w.buysKinds[r.selfFound ? "selfFound" : "classic"]) + '</div></td><td class="r">' + coins(r.price) + '</td><td class="r meta">' + esc(ago(r.ts)) + "</td></tr>").join("");
  return head + kinds + (list ? '<h3 class="later">' + esc(w.buysLast) + '</h3><div class="scroll loot-list"><table><tbody>' + list + "</tbody></table></div>" : "") + "</section>";
}

// Enchanters (CoA Bots 3.3.1, the user 25/11: "pouvoir follow même les top enchanteur du serveur horde/ally, les recettes rares
// apprises"): the ranking by faction and the rare formulas learned (webapp/enchanters.py), then the hourly line below.
// The feed's quality choice: every formula beyond the trainers (CoA Economy's "rare"), or blue and better.
let ENCH_MIN = 0;
document.addEventListener("change", event => {
  if (!event.target.matches("[data-enchmin]")) return;
  ENCH_MIN = Number(event.target.value);
  renderVivant();
});
// Whole gold pieces: a ranking reads "853 g", not "853 g 12 s 40 c" on two lines.
// Whole gold from 100 gold up; below, the coins (1 g 20 s, not a rounded "1 g").
const goldOnly = c => c == null ? "–" : c < 1000000 ? coins(c) : '<span class="coin g">' + num(Math.round(c / 10000)) + "</span>";
function vivantEnchanters(body, w) {
  const d = VIVANT.enchanters, e = w.ench;
  const classes = (typeof LAST !== "undefined" && LAST && LAST.classNames) || {};
  const who = name => PUBLIC ? esc(name) : '<a href="#armory/' + encodeURIComponent(name) + '">' + esc(name) + "</a>";
  if (!d) { body.innerHTML = '<section class="card"><p class="empty">' + esc(e.wait) + "</p></section>" + enchantersCard(w); return; }
  const side = key => {
    const rows = (d[key] || []).map((r, i) => '<tr><td class="meta">' + (i + 1) + "</td><td>" + who(r.name) + '<div class="meta">' +
      esc((classes[r.cls] || "#" + r.cls) + " · " + r.level) + '</div></td><td class="r">' + num(r.skill) + '</td><td class="r">' +
      (r.orders == null ? "–" : num(r.orders)) + '</td><td class="r nowrap">' + goldOnly(r.fees) + '</td><td class="r">' + num(r.rare) + "</td></tr>").join("");
    return '<section class="card"><h2>' + factionDot(key) + esc(e.top(e[key])) + ' <span class="sub">' + esc(e.count(num((d.count || {})[key] || 0))) + "</span></h2>" +
      (rows ? '<div class="scroll"><table><thead><tr><th></th><th></th><th class="r">' + esc(e.skill) + '</th><th class="r">' + esc(e.orders) +
        '</th><th class="r">' + esc(e.fees) + '</th><th class="r">' + esc(e.rare) + "</th></tr></thead><tbody>" + rows + "</tbody></table></div>"
        : '<p class="empty">' + esc(e.none) + "</p>") + "</section>";
  };
  const feed = ((ENCH_MIN ? d.feedBlue : d.feed) || []).map(f => '<tr><td class="meta">' + esc(ago(f.at)) + "</td><td>" + factionDot(f.faction) + who(f.name) + "</td><td>" +
    qualityName(f.formula, f.quality) + '</td><td class="meta">' + esc(e.how[f.how] || f.how) + (f.price ? " · " + goldOnly(f.price) : "") + "</td></tr>").join("");
  body.innerHTML = topicError(d) + (d.error ? '<div class="banner">' + esc(e.error) + "</div>" : "") +
    (d.orders ? "" : '<p class="meta">' + esc(e.ordersWait) + "</p>") +
    '<div class="grid two">' + side("horde") + side("alliance") + "</div>" +
    '<section class="card"><h2>' + esc(e.feed) + ' <span class="sub">' + esc(e.formulas(num(d.formulas || 0))) + '</span></h2><p class="meta">' + esc(e.feedHelp) + "</p>" +
    (d.journal ? '<div class="tabs"><select data-enchmin aria-label="quality">' + [0, 3].map(q => '<option value="' + q + '"' + (q === ENCH_MIN ? " selected" : "") + ">" +
      esc(e.feedMin[q]) + "</option>").join("") + "</select></div>" : "") +
    (feed ? '<div class="scroll"><table><tbody>' + feed + "</tbody></table></div>" : '<p class="empty">' + esc(d.journal ? e.feedNone : e.feedWait) + "</p>") + "</section>" +
    enchantersCard(w);
}

// Enchanters (CoA Economy's hourly line of CoaBots.log): what the bots' enchanters put on, and why not.
function enchantersCard(w) {
  const e = (VIVANT.hourly || {}).enchanters;
  const hhmm = t => new Date(t * 1000).toLocaleTimeString([], { hour: "2-digit", minute: "2-digit" });
  if (!e) return '<section class="card"><h2>' + esc(w.enchTitle) + '</h2><p class="empty">' + esc(w.enchNone) + "</p></section>";
  const why = Object.keys(w.enchReasons).filter(k => e[k]).map(k => w.enchReasons[k] + " " + num(e[k])).join(", ");
  return '<section class="card"><h2>' + esc(w.enchTitle) + '</h2><p class="meta">' + esc(w.hourlyAt(hhmm(e.at))) + "</p>" +
    vivantFigures([[w.enchOnline, num(e.online), ""], [w.enchTries, num(e.tries), ""], [w.enchPut, num(e.enchanted), ""], [w.enchDe, num(e.disenchanted), ""]]) +
    (why ? '<p class="meta">' + esc(w.enchWhy) + esc(why) + "</p>" : "") + "</section>";
}

// General loot: every find of BotLoot.log in one place (the Chat page's notable finds moved here, the user 24/11).
function vivantLoot(body, w) {
  body.innerHTML = VIVANT.loot ? lootCard(w, VIVANT.loot) : '<section class="card"><p class="empty">' + esc(w.lootNone) + "</p></section>";
  // No journal: on this PC's page, the journal lines worldserver.conf lacks and the button that writes them.
  if (!PUBLIC && document.getElementById("vvLogSetup") && typeof renderLogSetup === "function") renderLogSetup("vvLogSetup");
}

// One loot card (BotLoot.log): where (dungeon, raid, world) and how good. Dungeons and raids show rare and epic only
// (the user: "Non, bleu et épique"); the quality choice applies to the world's finds, and "epic" to every place. The server
// keeps 100 finds for each place and quality step (vivant.py keep_loot), so an epic filter is not cut to the 100 newest finds.
let LOOT_WHERE = "", LOOT_MIN = 3;
// The badge of a find followed by CoA Economy 3.4 (item trail): its last step, the price when there is one, the buyer.
function lootFate(w, f) {
  if (!f) return "";
  const price = f.copper && ["listed", "sold", "vendor"].includes(f.step) ? " " + goldOnly(f.copper) : "";
  const by = f.step === "sold" && f.by ? " " + esc(w.fateBy[f.by] || f.by) : "";
  return ' · <span class="fate fate-' + esc(f.step) + '"' + (f.at ? ' title="' + esc(ago(f.at)) + '"' : "") + ">" + esc(w.fate[f.step] || f.step) +
    price + by + "</span>";
}
// The trails kept, by last step: how many and the gold, rares and epics side by side (the quality select hides the rares).
const FATE_STEPS = ["looted", "equipped", "unworn", "listed", "sold", "expired", "vendor", "disenchanted", "destroyed"];
function lootSummary(w, summary) {
  const cols = [["3", w.fateRare], ["4", w.fateEpic]].filter(c => Number(c[0]) >= LOOT_MIN && summary[c[0]]);
  if (!cols.length) return "";
  const cell = (q, step) => {
    const c = (summary[q] || {})[step];
    if (!c || !c.n) return '<td class="r meta">–</td>';
    const gold = c.copper && step !== "looted" && step !== "equipped" ? " · " + goldOnly(c.copper) : "";
    return '<td class="r">' + num(c.n) + gold + "</td>";
  };
  const rows = FATE_STEPS.filter(s => cols.some(c => ((summary[c[0]] || {})[s] || {}).n))
    .map(s => '<tr><td><span class="fate fate-' + s + '">' + esc(w.fate[s]) + "</span></td>" + cols.map(c => cell(c[0], s)).join("") + "</tr>").join("");
  return '<h3>' + esc(w.fateSummary) + '</h3><table class="fate-summary"><thead><tr><th></th>' +
    cols.map(c => '<th class="r">' + esc(c[1]) + "</th>").join("") + "</tr></thead><tbody>" + rows + "</tbody></table>" +
    '<p class="meta">' + esc(w.fateLegend) + "</p>";
}
const LOOT_SHOWN = 100;
function lootCard(w, loot) {
  if (!loot) return "";
  const classes = (typeof LAST !== "undefined" && LAST && LAST.classNames) || {};
  const all = (loot.rows || []).filter(r => r.quality >= (r.where === "dungeon" || r.where === "raid" ? Math.max(3, LOOT_MIN) : LOOT_MIN));
  const shown = all.filter(r => !LOOT_WHERE || r.where === LOOT_WHERE).slice(0, LOOT_SHOWN);
  const pills = '<div class="tabs" role="tablist">' + ["", "dungeon", "raid", "world"].map(k => '<button type="button" data-lwhere="' + k + '" aria-selected="' +
    (k === LOOT_WHERE) + '">' + esc(k ? w.lootWhere[k] : w.lootAll) + (k ? " · " + Math.min(LOOT_SHOWN, all.filter(r => r.where === k).length) : "") + "</button>").join("") +
    ' <select data-lmin aria-label="quality">' + [4, 3, 2].map(q => '<option value="' + q + '"' + (q === LOOT_MIN ? " selected" : "") + ">" + esc(w.lootMin[q]) + "</option>").join("") +
    "</select></div>";
  const rows = shown.map(r => "<tr><td>" + qualityName(r.item, r.quality) + (r.count > 1 ? " x" + r.count : "") +
    '<div class="meta">ilvl ' + r.ilvl + lootFate(w, r.fate) + "</div></td><td>" + esc(r.bot) + '<div class="meta">' + esc(w.lootLevel(classes[r.cls] || "#" + r.cls, r.level)) +
    "</div></td><td>" + (r.map === undefined ? '<span class="meta">' + esc(w.lootWorld) + "</span>" : esc(r.mapName || "#" + r.map) + (r.kind === "raid" ? ' <span class="meta">raid</span>' : "") + (r.sim ? ' <span class="meta">' + esc(w.lootSim) + "</span>" : "")) +
    (r.bossName ? '<div class="meta">' + esc(r.bossName) + "</div>" : "") + '</td><td class="r meta">' + esc(ago(r.ts)) + "</td></tr>").join("");
  const body = !loot.log ? '<p class="empty">' + esc(w.lootOff) + "</p>" + (PUBLIC ? "" : '<div id="vvLogSetup" data-inside="1"></div>') : rows ? '<div class="scroll loot-list"><table><tbody>' + rows + "</tbody></table></div>" :
    '<p class="empty">' + esc(w.lootNone) + "</p>";
  return '<section class="card"><h2>' + esc(w.lootTitle) + "</h2>" + (loot.demo ? '<p class="meta">' + esc(w.lootDemo) + "</p>" : "") +
    (loot.trail ? '<p class="meta">' + esc(w.fateHelp) + "</p>" : "") + (loot.log ? pills : "") + body +
    (loot.summary ? lootSummary(w, loot.summary) : "") + "</section>";
}

document.addEventListener("click", event => {
  const pill = event.target.closest("[data-lwhere]");
  if (!pill) return;
  LOOT_WHERE = pill.dataset.lwhere;
  renderVivant();
});
document.addEventListener("change", event => {
  if (!event.target.matches("[data-lmin]")) return;
  LOOT_MIN = Number(event.target.value);
  renderVivant();
});

const KIND_COLORS = { invasion: "var(--horde)", rush: "#c96b3a", server_first: "var(--gold-bright)", guild: "var(--accent)", stuck: "#d6a03f",
  unstuck: "#7d9cc4", boss: "#b36df2", wipe: "var(--horde)", order: "var(--gold)", error: "#ff5a5a" };
let VIVANT_KIND = "";

function vivantEvents(body, w) {
  const rows = VIVANT.events || [];
  const kinds = Array.from(new Set(rows.map(e => e.kind))).sort();
  // The newest 10 only (the user, 05/12: 200 lines was far too long); the pills still count the 200.
  const shown = (VIVANT_KIND ? rows.filter(e => e.kind === VIVANT_KIND) : rows).slice(0, 10);
  const pills = '<div class="tabs" role="tablist">' + ["", ...kinds].map(k => '<button type="button" data-vkind="' + esc(k) + '" aria-selected="' +
    (k === VIVANT_KIND) + '">' + esc(k ? (w.kind[k] || k) : w.allKinds) + (k ? " · " + rows.filter(e => e.kind === k).length : "") + "</button>").join("") + "</div>";
  const lines = shown.map(e => '<tr><td class="meta">' + esc(ago(e.at)) + '</td><td><span style="color:' + (KIND_COLORS[e.kind] || "var(--text-muted)") + '">' +
    esc(w.kind[e.kind] || e.kind) + "</span></td><td>" + (e.bot ? "<strong>" + esc(e.bot) + "</strong> " : "") + esc(e.text) + "</td></tr>").join("");
  body.innerHTML = '<section class="card"><h2>' + esc(w.journal) + '</h2><p class="meta">' + esc(w.eventsHelp) + "</p>" + pills +
    (lines ? '<div class="scroll"><table><tbody>' + lines + "</tbody></table></div>" : '<p class="empty">' + esc(w.noEvent) + "</p>") + "</section>";
}

document.addEventListener("click", event => {
  const pill = event.target.closest("[data-vkind]");
  if (!pill) return;
  VIVANT_KIND = pill.dataset.vkind;
  renderVivant();
});

function vivantHealth(body, w) {
  const d = VIVANT.world || {};
  const h = d.health || {}, tick = h.tick_ms || {}, cpu = h.bots_us_per_tick || {};
  const real = ["world", "economy", "monde"].filter(k => !(VIVANT.demo || []).concat(VIVANT.missing || []).includes(k));
  const builds = real.reduce((s, k) => s + ((VIVANT[k] || {}).buildUs || 0), 0);
  const stuck = (h.stuck || []).map(s => "<tr><td>" + esc(s.name) + '</td><td class="meta">' + esc(s.zone || "") + "</td><td>" + esc(s.why) +
    '</td><td class="r meta">' + esc(w.since) + " " + esc(ago(s.since)) + "</td></tr>").join("");
  const journal = recentEvents(["stuck", "unstuck"], DAY);
  const stuckJournal = journal.length ? '<p class="meta">' + esc(w.stuckEvents) + '</p><div class="scroll"><table><tbody>' + journal.slice(0, 20).map(e =>
    '<tr><td class="meta">' + esc(ago(e.at)) + '</td><td><span style="color:' + KIND_COLORS[e.kind] + '">' + esc(w.kind[e.kind]) + "</span></td><td><strong>" + esc(e.bot) +
    "</strong> " + esc(e.text) + "</td></tr>").join("") + "</tbody></table></div>" : '<p class="empty">' + esc(w.noStuck) + "</p>";
  const day = stuckDay();
  const stuckCount = h.stuck ? num(h.stuck.length) : day ? day.count : "–";
  const ramp = d.ramp || {};
  const left = ramp.until ? Math.max(1, Math.ceil((ramp.until - Date.now() / 1000) / 60)) : null;
  // After the ramp the module's max still holds the start-up's spikes unless it measures from the ramp's end itself.
  const maxText = tick.max == null ? null : ramp.source === "conf" ? null : num(tick.max);
  const tickTile = ramp.ramping ? [w.tick, w.ramping, ramp.doneAt ? w.rampLeft(left) : w.rampFoot(num(ramp.online || 0), num(ramp.target || 0))]
    : [w.tick, tick.avg === null || tick.avg === undefined ? "–" : num(tick.avg) + " ms", maxText !== null || tick.max == null ? w.tickFoot(tick.p95 == null ? null : num(tick.p95), maxText)
      : (tick.p95 == null ? "" : w.botsCpuFoot(num(tick.p95)) + " · ") + w.maxSinceStart + " " + num(tick.max) + " ms"];
  // Under Server control (05/12): the tick, the players, the bots online and their curves are the server's health just above;
  // the stuck bots are the journal's Stuck tab below; the live log is the Logs zone (CoaBots.log).
  void tickTile; void stuck; void stuckJournal;
  body.innerHTML = topicError(d) + '<h2 class="part-title">' + esc(w.tabs.health) + "</h2>" + vivantFigures([
    [w.botsCpu, h.bots_us_per_tick ? one(cpu.avg / 1000) + " ms" : "–", h.bots_us_per_tick ? w.botsCpuFoot(one(cpu.p95 / 1000)) : w.perfNone], [w.build, one(builds / 1000) + " ms", w.buildFoot],
    [h.stuck ? w.stuck : stuckLabel(w, (day || {}).since), stuckCount, h.stuck ? "" : day ? (day.journal ? w.fromEvents : "") : w.soon]]) +
    '<section class="card">' + fold("strat", w.strategies, '<div id="vvStrat"></div>') + "</section>";
  if (!h.by_strategy_us) { document.getElementById("vvStrat").innerHTML = '<p class="empty">' + esc(w.perfOff) + "</p>"; return; }
  rankedList(document.getElementById("vvStrat"), h.by_strategy_us.map(s => ({ name: s.name, us: s.us })),
    { value: r => r.us, unit: "µs", line2: () => "" });
}

function liveLogCard(w) {
  if (PUBLIC) return "";                 // raw log lines: the local page only
  return '<section class="card"><h2>' + esc(w.liveLog) + '</h2><p class="meta">' + esc(w.logHelp) + '</p><input id="vvLogQ" type="search" placeholder="' + esc(w.logFilter) +
    '" value="' + esc(VIVANT_LOGQ) + '"><pre class="livelog" id="vvLog"></pre></section>';
}

function showLiveLog(w) {
  const pre = document.getElementById("vvLog");
  if (!pre) return;
  const lines = VIVANT.log, q = VIVANT_LOGQ.toLowerCase();
  if (!lines) { pre.textContent = w.noLog; return; }
  const shown = q ? lines.filter(l => l.toLowerCase().includes(q)) : lines;
  pre.innerHTML = shown.length ? shown.map(l => /error|fail|crash|assert/i.test(l) ? '<span class="log-bad">' + esc(l) + "</span>" : esc(l)).join("\n") : esc(w.noMatch);
  pre.scrollTop = pre.scrollHeight;
}

document.addEventListener("input", event => {
  if (event.target.id !== "vvLogQ") return;
  VIVANT_LOGQ = event.target.value;
  showLiveLog(VW());
});

document.addEventListener("click", event => {
  const tab = event.target.closest("[data-vivant]");
  if (!tab) return;
  VIVANT_TAB = tab.dataset.vivant;
  renderVivant();
});

function showVivantPage(page) {
  clearInterval(vivantTimer);
  if (page !== "vivant" && !(page === "gm" && typeof VIEW === "string" && VIEW === "control")) return;
  if (VIVANT) renderVivant();       // Living world, Economy, Groups: drawn at once from what is there, then read again
  loadVivant();
  vivantTimer = setInterval(() => { if (!document.hidden) loadVivant(); }, 15000);
}

document.getElementById("langButton").addEventListener("click", () => { if (PAGE === "vivant") renderVivant(); });
showVivantPage(PAGE);
if (PAGE === "pvp") pvpArenaNow();     // the PvP page may have been drawn before this file was read
