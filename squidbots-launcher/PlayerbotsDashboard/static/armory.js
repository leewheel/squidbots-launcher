/* SquidBots armory: find a character, bot or player, and open its sheet.
 *
 * "#armory" is the search, "#armory/Name" a character's sheet. The server side is webapp/armory.py
 * (under /api/armory). Item icons: icons/<name>.png when a game client is on this PC (webapp/icons.py), else
 * wow.zamimg.com (unless "webIcons" is false in dashboard.json), else the quality frame.
 * Without the server's DBC files or a client the sheet still opens: numbers instead of some names,
 * quality-coloured frames instead of icons. Only on the dashboard itself: the public copy leaves it out.
 */

const ARMORY_WORDS = {
  en: {
    fullPage: "Full page",
    hint: "Type the start of a character name (two letters at least).", none: "No character by that name.",
    topItemLevel: "Top item level", topAchievements: "Top achievement points", topAchievementCount: "Top achievements",
    topAll: "All", topPlayers: "Players", topBots: "Bots", topNone: "Nobody yet.", topBotsNoAchievements: "The bots earn no achievements.",
    topEvery: (at, min) => "as of " + at + ", read again every " + min + " min", topIlvlHelp: "Average item level worn, 10 pieces at least.",
    unitIlvl: "item level", unitPoints: "points", unitCount: "achievements",
    bot: "bot", hoursPlayed: h => h + " h played", seeOnMap: "See on the map", guildNone: "no guild",
    loading: "Loading…", failed: "The dashboard did not answer.", level: "Level",
    backToSearch: "← Search the armory", copyLink: "Copy link", linkCopied: "Link copied",
    avgItemLevel: "Average item level", empty: "Empty", itemLevel: n => "Item level " + n,
    origin: { self: "Self-craft", crafted: "Crafted", unknown: "Origin unknown", untracked: "Not tracked", honor: "Honor vendor", pvpvendor: "Honor vendor", pvplikely: "Honor vendor", conquest: "Conquest vendor", loot: "Looted", quest: "Quest reward", vendor: "Bought from a vendor",
      auction: "Auction House (AH)", trade: "Traded", mail: "Received by mail", craft: "Crafted", start: "Starting gear", dungeonsim: "Dungeon loot", dungeon: "Dungeon loot", raid: "Raid loot", raidsim: "Raid loot", guildbank: "Guild bank", gift: "Gift from an alt", invasion: "Invasion reward", selfcraft: "Self-craft" }, craftedBy: n => "Crafted by " + n, giftFrom: n => "Gift from " + n, enchantedBy: n => "Enchanted by " + n,
    enchanting: "Enchanter", enchSkill: n => "Enchanting " + n, enchFormulas: "Formulas no trainer teaches", enchNoFormula: "None yet: only the trainers' formulas.",
    enchOrders: "Last orders served", enchNoOrder: "No order served yet.", enchFor: (e, item, who) => e + " on " + item + " for " + who,
    pvpLikelyHelp: "Origin not recorded: only PvP vendors sell this piece (honor, arena or a battleground's reputation).",
    arenaRating: (k, r, w, g) => k + " arena: " + r + " (" + w + " won of " + g + ")",
    originHelp: "Origin: CoA Bots 3.3 notes where a green or better piece came from when it is put on; white and grey pieces are not tracked, and a piece with no note shows “Origin unknown”, or “Honor vendor” when only PvP vendors sell it (then a guess, as its tooltip says).",
    enchanted: (n, m) => n + " of " + m + " pieces enchanted", enchantedMark: "Enchanted",
    requires: n => "Requires level " + n, armorValue: n => n + " Armor", damageRange: (a, b) => a + " - " + b + " Damage",
    speed: n => "Speed " + n, dps: n => "(" + n + " damage per second)",
    statsTitle: "Stats", statsSaved: "Saved by the server at the character's last save.",
    statsGear: "Added up from the gear: the server does not save this character's stats (see How it works).",
    professions: "Professions", noProfessions: "No profession yet.",
    achievements: "Latest achievements", earned: n => n + " earned", points: n => n + " points", noAchievements: "None yet.",
    gold: "Gold", goldNow: "on the character, as of its last save",
    goldCurve: n => "One value a day, " + n + (n === 1 ? " day" : " days") + " so far (90 kept).",
    goldNoCurve: "The curve fills in from the dashboard's first survey of the day (once an hour).",
    events: "Latest changes", noEvents: "Nothing recorded yet.",
    eventsOrigin: "CoA Bots 3.3 keeps only when each piece still owned was first put on; CoA Bots 3.3.1 adds enchantments and every change.",
    equip: "equip", enchantOn: (e, item) => "enchant " + e + " on " + item,   // HTML: e and item come escaped
    regear: n => "regear: " + n + (n === 1 ? " piece" : " pieces"), autogear: "autogear",
    /* private:start */noNames: "The server's DBC files were not found (dbcDir in dashboard.json): some names show as numbers.",/* private:end */
    /* private:start */noIcons: "No game client found (gameClient in dashboard.json) and web icons are off: items show their quality frame instead of an icon.",/* private:end */
    howTitle: "How it works",
/* private:start */
    how: {
      search: "<p>A search on <code>characters.name</code> starting with what you type: letters (one space at most, as in a bot's surname), sent to the "
        + "database as a hex literal, so nothing typed here can change the query. Bots are the characters of the "
        + "<code>RNDBOT…</code> accounts (mod-playerbots); a bot shows its zone, a player does not.</p>",
      sheet: "<p>Gear: <code>character_inventory</code> (bag 0, slots 0-18) → <code>item_instance</code> (enchantments, "
        + "random suffix) → <code>world.item_template</code>. Enchantments and gems are named from "
        + "<code>SpellItemEnchantment.dbc</code>, suffixes from <code>ItemRandomProperties.dbc</code> / "
        + "<code>ItemRandomSuffix.dbc</code>.</p><p>Stats come from <code>character_stats</code>, which the server "
        + "fills only with <code>PlayerSave.Stats.MinLevel</code> above 0 in worldserver.conf; otherwise the sheet "
        + "adds up the gear. Professions: <code>character_skills</code> with <code>SkillLine.dbc</code>. "
        + "Achievements: <code>character_achievement</code> with <code>Achievement.dbc</code> (names and points).</p>"
        + "<p>Icons: <code>item_template.displayid</code> → <code>world.itemdisplayinfo_dbc</code> (CoA's own looks), "
        + "else <code>ItemDisplayInfo.dbc</code> → the icon's name. The picture comes from a game client on this PC "
        + "(extracted once into <code>icons/</code>, never published), else from <code>wow.zamimg.com</code> "
        + "(<code>\"webIcons\": false</code> in dashboard.json turns that off), else the quality frame.</p>",
    },/* private:end */
    slots: ["Head", "Neck", "Shoulder", "Shirt", "Chest", "Waist", "Legs", "Feet", "Wrist", "Hands", "Finger", "Finger",
            "Trinket", "Trinket", "Back", "Main hand", "Off hand", "Ranged", "Tabard"],
  },
  fr: {
    fullPage: "Page complète",
    hint: "Tapez le début d'un nom de personnage (deux lettres au moins).", none: "Aucun personnage de ce nom.",
    topItemLevel: "Meilleur niveau d'objet", topAchievements: "Meilleurs points de hauts faits", topAchievementCount: "Le plus de hauts faits",
    topAll: "Tous", topPlayers: "Joueurs", topBots: "Bots", topNone: "Personne pour l'instant.", topBotsNoAchievements: "Les bots n'obtiennent pas de hauts faits.",
    topEvery: (at, min) => "au " + at + ", relu toutes les " + min + " min", topIlvlHelp: "Niveau d'objet moyen porté, 10 pièces au moins.",
    unitIlvl: "niveau d'objet", unitPoints: "points", unitCount: "hauts faits",
    bot: "bot", hoursPlayed: h => h + " h jouées", seeOnMap: "Voir sur la carte", guildNone: "sans guilde",
    loading: "Chargement…", failed: "Le dashboard n'a pas répondu.", level: "Niveau",
    backToSearch: "← Chercher dans l'armurerie", copyLink: "Copier le lien", linkCopied: "Lien copié",
    avgItemLevel: "Niveau d'objet moyen", empty: "Vide", itemLevel: n => "Niveau d'objet " + n,
    origin: { self: "Fabriqué par lui-même", crafted: "Fabriqué", unknown: "Origine inconnue", untracked: "Non suivi", honor: "Marchand d’honneur", pvpvendor: "Marchand d’honneur", pvplikely: "Marchand d’honneur", conquest: "Marchand de conquête", loot: "Butin", quest: "Récompense de quête", vendor: "Acheté à un marchand",
      auction: "Hôtel des ventes (HV)", trade: "Échangé", mail: "Reçu par courrier", craft: "Fabriqué", start: "Équipement de départ", dungeonsim: "Butin de donjon", dungeon: "Butin de donjon", raid: "Butin de raid", raidsim: "Butin de raid", guildbank: "Banque de guilde", gift: "Don d’un autre personnage", invasion: "Récompense d’invasion", selfcraft: "Fabriqué par lui-même" }, craftedBy: n => "Fabriqué par " + n, giftFrom: n => "Don de " + n, enchantedBy: n => "Enchanté par " + n,
    enchanting: "Enchanteur", enchSkill: n => "Enchantement " + n, enchFormulas: "Formules qu’aucun entraîneur n’enseigne", enchNoFormula: "Aucune pour l’instant : seulement celles des entraîneurs.",
    enchOrders: "Dernières commandes servies", enchNoOrder: "Aucune commande servie pour l’instant.", enchFor: (e, item, who) => e + " sur " + item + " pour " + who,
    pvpLikelyHelp: "Provenance non notée : seuls les marchands JcJ vendent cette pièce (honneur, arène ou réputation d’un champ de bataille).",
    arenaRating: (k, r, w, g) => "Arène " + k + " : " + r + " (" + w + " gagnées sur " + g + ")",
    originHelp: "Provenance : CoA Bots 3.3 note d’où vient une pièce verte ou mieux quand elle est équipée ; les pièces blanches et grises ne sont pas suivies, et une pièce sans note dit « Origine inconnue », ou « Marchand d’honneur » quand seuls les marchands JcJ la vendent (une supposition alors, comme le dit son infobulle).",
    enchanted: (n, m) => n + " pièce" + (n > 1 ? "s" : "") + " enchantée" + (n > 1 ? "s" : "") + " sur " + m, enchantedMark: "Enchanté",
    requires: n => "Niveau " + n + " requis", armorValue: n => "Armure : " + n,
    damageRange: (a, b) => "Dégâts : " + a + " - " + b, speed: n => "Vitesse " + n, dps: n => "(" + n + " dégâts par seconde)",
    statsTitle: "Caractéristiques", statsSaved: "Enregistrées par le serveur à la dernière sauvegarde du personnage.",
    statsGear: "Additionnées depuis l'équipement : le serveur n'enregistre pas les caractéristiques de ce personnage (voir Comment ça marche).",
    professions: "Métiers", noProfessions: "Aucun métier pour l'instant.",
    achievements: "Derniers hauts faits", earned: n => n + " obtenus", points: n => n + " points", noAchievements: "Aucun pour l'instant.",
    gold: "Or", goldNow: "sur le personnage, à sa dernière sauvegarde",
    goldCurve: n => "Une valeur par jour, " + n + (n === 1 ? " jour" : " jours") + " pour l’instant (90 gardés).",
    goldNoCurve: "La courbe se remplit dès le premier relevé du jour du dashboard (une fois par heure).",
    events: "Dernières évolutions", noEvents: "Rien d’enregistré pour l’instant.",
    eventsOrigin: "CoA Bots 3.3 ne garde que la première pose de chaque pièce encore possédée ; CoA Bots 3.3.1 ajoute les enchantements et chaque changement.",
    equip: "équipe", enchantOn: (e, item) => "enchante " + e + " sur " + item,
    regear: n => "rééquipement : " + n + (n === 1 ? " pièce" : " pièces"), autogear: "auto-équipement",
    /* private:start */noNames: "Les fichiers DBC du serveur sont introuvables (dbcDir dans dashboard.json) : certains noms s'affichent en nombres.",/* private:end */
    /* private:start */noIcons: "Aucun client de jeu trouvé (gameClient dans dashboard.json) et icônes web désactivées : les objets gardent leur cadre de qualité au lieu d'une icône.",/* private:end */
    howTitle: "Comment ça marche",
    how: null,           // the English text: table and file names read the same
    slots: ["Tête", "Cou", "Épaules", "Chemise", "Torse", "Taille", "Jambes", "Pieds", "Poignets", "Mains", "Doigt", "Doigt",
            "Bijou", "Bijou", "Dos", "Main droite", "Main gauche", "À distance", "Tabard"],
  },
  zh: {
    fullPage: "整页显示",
    hint: "输入角色名的开头（至少两个字）。", none: "没有叫这个名字的角色。",
    bot: "机器人", hoursPlayed: h => "已游戏 " + h + " 小时", seeOnMap: "在地图上查看", guildNone: "无公会",
    loading: "加载中……", failed: "仪表盘没有响应。", level: "等级",
    backToSearch: "← 返回装备库搜索", copyLink: "复制链接", linkCopied: "链接已复制",
    avgItemLevel: "平均装备等级", empty: "空", itemLevel: n => "物品等级 " + n,
    //By leewheel 20261224 回植上游 3.6.1：装备来源中文词条（未记录/未追踪/荣誉商人/团队模拟掉落）
    origin: { self: "自制", crafted: "他人制造", unknown: "来源未知", untracked: "未追踪", honor: "荣誉商人", pvpvendor: "荣誉商人", pvplikely: "荣誉商人", loot: "拾取", quest: "任务奖励", vendor: "商人购买",
      auction: "拍卖行", trade: "交易获得", mail: "邮寄获得", craft: "制造", start: "初始装备", dungeonsim: "副本掉落", dungeon: "副本掉落", raid: "团队副本掉落", raidsim: "团队副本掉落", guildbank: "公会银行", gift: "小号赠送", invasion: "入侵奖励", selfcraft: "自制" },
    craftedBy: n => "由 " + n + " 制造", giftFrom: n => "来自 " + n + " 的赠送", enchantedBy: n => "由 " + n + " 附魔",
    enchanting: "附魔师", enchSkill: n => "附魔 " + n, enchFormulas: "训练师不教的配方", enchNoFormula: "还没有：只有训练师教的配方。",
    enchOrders: "最近服务的订单", enchNoOrder: "还没有服务过订单。", enchFor: (e, item, who) => "为 " + who + " 给 " + item + " 附上 " + e,
    pvpLikelyHelp: "来源未记录：这件物品只有 PvP 商人出售（荣誉、竞技场或战场声望）。",
    //By leewheel 20261230 补齐上游 3.7 新增中文词条：竞技场评级行
    arenaRating: (k, r, w, g) => k + " 竞技场：" + r + "（" + g + " 场中胜 " + w + " 场）",
    originHelp: "来源：CoA Bots 3.3 会在装备穿上时记录精良及以上物品的来历；白色和灰色物品不追踪，没有记录时显示「来源未知」，若只有 PvP 商人出售则显示「荣誉商人」（属推测，见提示）。",
    enchanted: (n, m) => m + " 件中有 " + n + " 件已附魔", enchantedMark: "已附魔",
    requires: n => "需要等级 " + n, armorValue: n => n + " 点护甲", damageRange: (a, b) => a + " - " + b + " 伤害",
    speed: n => "速度 " + n, dps: n => "（每秒 " + n + " 点伤害）",
    statsTitle: "属性", statsSaved: "由服务器在角色上次存档时记录。",
    statsGear: "由装备累加得出：服务器不保存这个角色的属性（详见「工作原理」）。",
    professions: "专业", noProfessions: "还没有专业。",
    achievements: "成就", earned: n => "已获得 " + n + " 个", points: n => n + " 点", noAchievements: "还没有。",
    gold: "金币", goldNow: "角色身上，以上次存档为准",
    goldCurve: n => "每天一个值，目前 " + n + " 天（保留 90 天）。",
    goldNoCurve: "曲线从仪表盘当天第一次统计（每小时一次）开始积累。",
    events: "最近变动", noEvents: "还没有记录。",
    eventsOrigin: "CoA Bots 3.3 只记录当前仍持有的每件装备首次穿上的时间；CoA Bots 3.3.1 起还会记录附魔与每次变动。",
    equip: "装备", enchantOn: (e, item) => "给 " + item + " 附上 " + e,
    regear: n => "换装：" + n + " 件", autogear: "自动换装",
    noNames: "没找到服务器的 DBC 文件（面板配置文件 里的 数据表目录设置）：部分名称显示为数字。",
    noIcons: "没找到游戏客户端（面板配置文件 里的 客户端路径设置）且网页图标已关闭：物品显示品质边框而非图标。",
    howTitle: "工作原理",
    how: {
      search: "<p>搜索是在 <code>characters.name</code> 上按你输入的内容做前缀匹配：字母（最多一个空格，机器人的姓氏就是这样），"
        + "以十六进制字面量发给数据库，因此这里输入的任何内容都无法改动查询本身。机器人是 "
        + "<code>RNDBOT…</code> 账号下的角色（机器人模块）；机器人会显示所在地区，玩家不会。</p>",
      sheet: "<p>装备：<code>character_inventory</code>（背包 0，槽位 0-18）→ <code>item_instance</code>（附魔、"
        + "随机后缀）→ <code>world.item_template</code>。附魔与宝石名称来自 "
        + "<code>法术附魔数据表</code>，后缀来自 <code>随机属性数据表</code> / "
        + "<code>随机后缀数据表</code>。</p><p>属性来自 <code>character_stats</code>，只有 服务端主配置文件 里 "
        + "<code>PlayerSave.Stats.MinLevel</code> 大于 0 时服务器才会写它；否则这一页改为累加装备属性。专业："
        + "<code>character_skills</code> 配合 <code>技能数据表</code>。成就：<code>character_achievement</code> 配合 "
        + "<code>成就数据表</code>（名称与点数）。</p>"
        + "<p>图标：<code>item_template.displayid</code> → <code>world.itemdisplayinfo_dbc</code>（CoA 自己的外观），"
        + "否则 <code>物品显示数据表</code> → 图标名。图片来自本机游戏客户端"
        + "（解包一次到 <code>icons/</code>，不随包发布），否则来自 <code>wow.zamimg.com</code>"
        + "（面板配置文件 里 <code>\"网页图标设置\": false</code> 可关闭），再否则显示品质边框。</p>",
    },
    slots: ["头部", "颈部", "肩部", "衬衣", "胸部", "腰部", "腿部", "脚部", "手腕", "手部", "手指", "手指",
            "饰品", "饰品", "背部", "主手", "副手", "远程", "战袍"],
  
    //By leewheel 20261206 上游合并后新增的排行榜词条，补齐中文，避免装备库排行榜回退英文
    topItemLevel: "最高装等", topAchievements: "最高成就点数", topAchievementCount: "成就最多",
    topAll: "全部", topPlayers: "玩家", topBots: "机器人", topNone: "目前还没有。", topBotsNoAchievements: "机器人不会获得成就。",
    topEvery: (at, min) => "截至 " + at + "，每 " + min + " 分钟重新读取", topIlvlHelp: "身上装备的平均物品等级，至少十件。",
    unitIlvl: "装等", unitPoints: "点", unitCount: "个成就",
    //End By leewheel
  },
};
// The shared page names no setting nor file; a signed-in administrator is given the full sentences (TIPS, vivant.js).
const ARMORY_VISITOR_WORDS = {
  en: { noNames: "Some names show as numbers here.", noIcons: "No icons here: items show their quality frame instead." },
  fr: { noNames: "Certains noms s'affichent ici en nombres.", noIcons: "Pas d'icônes ici : les objets gardent leur cadre de qualité." },
  //By leewheel 20261230 补齐中文词表：访客页的装备库提示（公开页面不暴露服务器设置，只说结果）
  zh: { noNames: "这里有些名称显示为数字。", noIcons: "这里没有图标：物品改为显示品质边框。" },
};
const AW = () => {
  const words = ARMORY_WORDS[lang] || ARMORY_WORDS.en, tips = typeof TIPS === "object" && TIPS;
  return PUBLIC ? { ...words, ...(ARMORY_VISITOR_WORDS[lang] || ARMORY_VISITOR_WORDS.en), ...(tips ? tips.armory[lang] || tips.armory.en : {}) } : words;
};
const armoryHow = key => PUBLIC ? "" : '<details class="how"><summary>' + esc(AW().howTitle) + "</summary>"
  + (AW().how || ARMORY_WORDS.en.how)[key] + "</details>";
const armoryHost = () => document.getElementById("armory");
const armoryName = () => hashParts().slice(1).join("/");
const ZAMIMG = name => "https://wow.zamimg.com/images/wow/icons/large/" + encodeURIComponent(name) + ".jpg";
const noIconSource = icons => !icons || (!icons.local && !icons.web);
const characterLine = c => esc(c.race) + " " + esc(c.class) + (c.spec ? " · " + esc(c.spec) : "");

async function armoryApi(path) {
  try {
    const answer = await fetch("/api/armory" + path, { cache: "no-store" });
    const data = await answer.json();
    if (!answer.ok && !data.error) data.error = AW().failed;
    return data;
  } catch (error) {
    return { error: AW().failed };
  }
}

function sessionGet(key) {
  try { return sessionStorage.getItem(key); } catch (error) { return null; }
}

let armoryTimer = null;
function renderArmory() {
  const name = armoryName();
  document.getElementById("pageTitle").textContent = name || W.pageTitles.armory;
  if (name) { renderCharacter(name); return; }
  const host = armoryHost();
  host.innerHTML = '<section class="card"><h2>' + esc(W.pageTitles.armory) + "</h2>"
    + '<div id="armoryNotes"></div>'
    + '<input id="armorySearch" type="search" autocomplete="off" class="wide-input">'
    + '<div id="armoryResults"><p class="empty"></p></div></section>'
    + '<section class="card" id="armoryTops"></section>' + armoryHow("search");
  const input = document.getElementById("armorySearch");
  input.placeholder = AW().hint;
  input.value = sessionGet("squidbots-armory") || "";
  input.addEventListener("input", () => {
    clearTimeout(armoryTimer);
    armoryTimer = setTimeout(searchArmory, 300);
  });
  searchArmory();
  loadTops();
  armoryApi("/status").then(status => {
    const notes = document.getElementById("armoryNotes");
    if (!notes) return;
    if (status.error) { notes.innerHTML = '<p class="armory-note bad-text">' + esc(serverSays(status.error)) + "</p>"; return; }
    notes.innerHTML = (status.names ? "" : '<p class="armory-note">' + esc(AW().noNames) + "</p>")
      + (noIconSource(status.icons) ? '<p class="armory-note">' + esc(AW().noIcons) + "</p>" : "");
  });
}

async function searchArmory() {
  const input = document.getElementById("armorySearch");
  if (!input) return;
  const text = input.value.trim();
  try { sessionStorage.setItem("squidbots-armory", text); } catch (error) { /* ignore */ }
  const results = document.getElementById("armoryResults");
  if (text.length < 2) { results.innerHTML = '<p class="empty">' + esc(AW().hint) + "</p>"; return; }
  const data = await armoryApi("?name=" + encodeURIComponent(text));
  if (input.value.trim() !== text) return;              // typed on meanwhile
  if (data.error) { results.innerHTML = '<p class="empty bad-text">' + esc(serverSays(data.error)) + "</p>"; return; }
  if (!data.characters.length) { results.innerHTML = '<p class="empty">' + esc(AW().none) + "</p>"; return; }
  results.innerHTML = '<div class="char-grid">' + data.characters.map(c =>
    '<a class="char-card link" href="#armory/' + encodeURIComponent(c.name) + '"><div class="char-head">'
    + factionDot(c.faction) + "<b>" + esc(c.name) + "</b>"
    + (c.bot ? '<span class="badge">' + esc(AW().bot) + "</span>" : "") + '<span class="bc-lvl">' + c.level + "</span></div>"
    + '<div class="meta">' + characterLine(c) + "</div>"
    + '<div class="meta">' + esc(c.guild || AW().guildNone) + (c.hours === undefined ? "" : " · " + esc(AW().hoursPlayed(num(c.hours)))) + "</div>"
    + (c.bot ? '<div class="meta">' + esc(c.zone || "") + "</div>" : "")
    + "</a>").join("") + "</div>";
}

// The front page's tops (the server reads them every 10 minutes): who to open without knowing a name.
let ARMORY_TOP = null, ARMORY_TOP_KIND = sessionGet("squidbots-armory-top") || "all";
async function loadTops() {
  renderTops();                       // what was read before, or "Loading…"
  ARMORY_TOP = await armoryApi("/top");
  renderTops();
}
function renderTops() {
  const host = document.getElementById("armoryTops"), words = AW(), data = ARMORY_TOP;
  if (host && !data && typeof loadingHtml === "function") host.innerHTML = loadingHtml(words.loading);   // 2-3 s the first time (05/12)
  if (!host || !data) return;
  if (data.error) { host.innerHTML = '<p class="empty bad-text">' + esc(serverSays(data.error)) + "</p>"; return; }
  const kinds = [["all", words.topAll], ["players", words.topPlayers], ["bots", words.topBots]];
  // One card a line, as on the game's site: the rank, the name and "Level 60 Class", the value and its unit; the edge in the
  // faction's colour, the first three ranks in gold, silver and bronze.
  const list = (rows, unit, empty) => rows.length ? '<ol class="top-list">' + rows.map((c, i) =>
      '<li><a class="top-row ' + esc(c.faction || "") + (i < 3 ? " top-" + (i + 1) : "") + '" href="#armory/' + encodeURIComponent(c.name) + '">'
      + '<span class="top-rank">' + (i + 1) + '</span><span class="top-who"><b>' + esc(c.name) + "</b>"
      + '<span class="meta">' + esc(words.level) + " " + c.level + " " + esc(c.class)
      + (c.bot ? ' <span class="badge">' + esc(words.bot) + "</span>" : "") + "</span></span>"
      + '<span class="top-value"><b>' + num(c.value) + "</b>" + (unit ? '<span class="meta">' + esc(unit) + "</span>" : "") + "</span></a></li>").join("") + "</ol>"
    : '<p class="empty">' + esc(empty) + "</p>";
  const column = (title, sub, rows, unit, empty) => '<div><h2>' + esc(title) + "</h2>" + (sub ? '<p class="meta">' + esc(sub) + "</p>" : "")
    + list(rows, unit, empty) + "</div>";
  const achievements = data.achievements ? data.achievements[ARMORY_TOP_KIND] || [] : null;
  const at = new Date(data.at * 1000).toLocaleTimeString(lang === "fr" ? "fr-FR" : (lang === "zh" ? "zh-CN" : "en-GB"), { hour: "2-digit", minute: "2-digit" });
  host.innerHTML = '<div class="tabs" role="tablist">' + kinds.map(([k, label]) => '<button type="button" role="tab" data-top="' + k
      + '" aria-selected="' + (k === ARMORY_TOP_KIND) + '">' + esc(label) + "</button>").join("") + "</div>"
    + '<div class="grid two top-columns">'
    + column(words.topItemLevel, words.topIlvlHelp, (data.itemLevel || {})[ARMORY_TOP_KIND] || [], words.unitIlvl, words.topNone)
    + (achievements === null ? "" : column(data.unit === "points" ? words.topAchievements : words.topAchievementCount, "", achievements,
      data.unit === "points" ? words.unitPoints : words.unitCount, ARMORY_TOP_KIND === "bots" ? words.topBotsNoAchievements : words.topNone))
    + '</div><p class="meta">' + esc(words.topEvery(at, Math.round(data.every / 60))) + "</p>";
}
document.addEventListener("click", event => {
  const button = event.target.closest && event.target.closest("[data-top]");
  if (!button) return;
  ARMORY_TOP_KIND = button.dataset.top;
  try { sessionStorage.setItem("squidbots-armory-top", ARMORY_TOP_KIND); } catch (error) { /* ignore */ }
  renderTops();
});

// The paper doll, in the game's own order: left column, right column, then the weapons.
const DOLL_LEFT = [0, 1, 2, 14, 4, 3, 18, 8];
const DOLL_RIGHT = [9, 5, 6, 7, 10, 11, 12, 13];
const DOLL_BOTTOM = [15, 16, 17];
let SHEET = null;

// "23/11 11:00": the user's own short form for the latest changes.
function shortDate(ts) {
  const d = new Date(ts * 1000), two = n => String(n).padStart(2, "0");
  return two(d.getDate()) + "/" + two(d.getMonth() + 1) + " " + two(d.getHours()) + ":" + two(d.getMinutes());
}

// "22/11 10:25 equip [Item] · Crafted", "23/11 11:00 enchant Crusader on [Item]".
function eventLine(e, words) {
  const item = '<b class="gear-name q' + (e.quality || 0) + '">[' + esc(e.name) + "]</b>";
  const source = e.source === "gift" && e.giver ? words.giftFrom(e.giver) : e.source ? (words.origin || {})[e.source] || e.source : e.kind === "equip" ? (words.origin || {}).unknown || "" : "";
  if (e.kind === "regear") return '<span class="meta">' + esc(shortDate(e.at)) + "</span> " + esc(words.regear(e.count || 0))
    + ' <span class="meta">(' + esc(e.source === "autogear" ? words.autogear : e.source) + ")</span>";
  const what = e.kind === "enchant" ? words.enchantOn(esc(e.enchant || "?"), item) + (e.enchantedBy ? ' <span class="meta">· ' + esc(words.enchantedBy(e.enchantedBy)) + "</span>" : "")
    : esc(e.kind === "equip" ? words.equip : e.kind) + " " + item + (source ? ' <span class="meta">· ' + esc(source) + "</span>" : "");
  return '<span class="meta">' + esc(shortDate(e.at)) + "</span> " + what;
}

// The character's gold, one value a day: a small line, or a word while there are fewer than 2 days.
function goldCurve(days, words) {
  if (days.length < 2) return '<p class="meta">' + esc(days.length ? words.goldCurve(1) + " " + words.goldNoCurve : words.goldNoCurve) + "</p>";
  const values = days.map(d => d[1]), low = Math.min(...values), high = Math.max(...values), span = high - low || 1;
  const w = 280, h = 56, step = w / (days.length - 1);
  const points = values.map((v, i) => (i * step).toFixed(1) + "," + (h - 4 - (v - low) / span * (h - 8)).toFixed(1)).join(" ");
  return '<svg class="sheet-gold-curve" viewBox="0 0 ' + w + " " + h + '" preserveAspectRatio="none" role="img" aria-label="'
    + esc(words.gold) + '"><polyline points="' + points + '" fill="none" stroke="var(--gold, #d9a520)" stroke-width="2" vector-effect="non-scaling-stroke"/></svg>'
    + '<p class="meta">' + coins(low) + " – " + coins(high) + " · " + esc(words.goldCurve(days.length)) + "</p>";
}

function sheetDate(ts) {
  if (!ts) return "";
  return new Date(ts * 1000).toLocaleString(lang === "fr" ? "fr-FR" : (lang === "zh" ? "zh-CN" : "en-GB"), { dateStyle: "medium", timeStyle: "short" });
}

// `popup`: the sheet goes in the window opened from the Bots page (openArmoryPopup) instead of the Armory page.
async function renderCharacter(name, popup) {
  const host = popup || armoryHost();
  const words = AW();
  if (popup || !SHEET || SHEET.name !== name) host.innerHTML = '<p class="empty">' + esc(words.loading) + "</p>";
  const data = await armoryApi("/character?name=" + encodeURIComponent(name));
  if (popup ? popup.dataset.sheet !== name : PAGE !== "armory" || armoryName() !== name) return;   // gone elsewhere meanwhile
  const back = popup ? "" : '<p class="back-link"><a href="#armory">' + esc(words.backToSearch) + "</a></p>";
  if (data.error) {
    host.innerHTML = back + '<p class="empty bad-text">' + esc(serverSays(data.error)) + "</p>";
    return;
  }
  if (!popup) SHEET = data;
  const bySlot = {};
  for (const piece of data.gear) bySlot[piece.slot] = piece;
  const tile = (slot, side) => {
    const piece = bySlot[slot];
    const label = words.slots[slot];
    if (!piece) {
      return '<div class="gear-slot empty ' + side + '"><span class="gear-icon"></span><span class="gear-text">'
        + '<span class="gear-name">' + esc(label) + '</span><span class="meta">' + esc(words.empty) + "</span></span></div>";
    }
    // The item's own icon: from the game client on this PC, else from the web, else the slot's initials.
    const icons = data.icons || {};
    const source = !piece.icon ? "" : icons.local ? "icons/" + encodeURIComponent(piece.icon) + ".png" : icons.web ? ZAMIMG(piece.icon) : "";
    const face = source ? '<img src="' + esc(source) + '" alt="" data-icon-name="' + esc(piece.icon) + '" data-initials="'
      + esc(label.slice(0, 2)) + '">' : esc(label.slice(0, 2));
    return '<div class="gear-slot ' + side + (piece.enchant ? " enchanted" : "") + '" tabindex="0" data-slot="' + slot + '"><span class="gear-icon q' + piece.quality
      + (source ? " has-icon" : "") + '">' + face + (piece.enchant ? '<span class="ench-mark" title="' + esc(words.enchantedMark) + '">✦</span>' : "") + '</span><span class="gear-text"><span class="gear-name q' + piece.quality + '">'
      + esc(piece.name) + '</span><span class="meta">' + esc(label) + " · " + piece.itemLevel
      + (piece.origin ? ' · <span class="origin">' + esc(originWord(piece, words)) + "</span>" : "") + "</span></span></div>";
  };
  // Enchanted pieces: worn pieces with a permanent enchantment, out of the worn ones (shirt and tabard left out).
  const worn = data.gear.filter(p => p.slot !== 3 && p.slot !== 18);
  const enchantedLine = '<span class="sheet-ench">' + esc(words.enchanted(worn.filter(p => p.enchant).length, worn.length)) + "</span>";
  const stats = data.stats.values.length
    ? '<table class="details">' + data.stats.values.map(v => "<tr><th>" + esc(v.name) + "</th><td>"
      + esc(Number.isInteger(v.value) ? num(v.value) : one(v.value)) + "</td></tr>").join("") + "</table>"
    : '<p class="empty">—</p>';
  // A visitor of the shared page (webapp/access.py) gets no gold and no professions of a player (achievements yes: the user, 05/12).
  const skills = !data.skills ? "" : data.skills.length ? data.skills.map(k => '<div class="skill"><div class="skill-head"><b>' + esc(k.name)
    + '</b><span class="meta">' + k.value + " / " + k.max + '</span></div><div class="skill-bar"><i style="width:'
    + Math.round(100 * k.value / Math.max(1, k.max)) + '%"></i></div></div>').join("")
    : '<p class="empty">' + esc(words.noProfessions) + "</p>";
  const earned = data.achievements;
  const achievements = !earned ? "" : earned.latest.length ? '<ul class="events">' + earned.latest.map(a =>
    '<li><span class="dot live"></span><span><b>' + esc(a.name) + '</b><br><span class="meta">' + esc(sheetDate(a.at))
    + "</span></span></li>").join("") + "</ul>" : '<p class="empty">' + esc(words.noAchievements) + "</p>";
  // The gold now sits at the top, beside the stats (the user 26/11); the card below keeps the 90-day curve.
  const goldNow = data.money === undefined ? "" : '<span class="stats-gold" title="' + esc(words.goldNow) + '">' + coins(data.money || 0) + "</span>";
  const gold = data.money === undefined ? "" : '<section class="card"><h2>' + esc(words.gold) + "</h2>" + goldCurve(data.moneyDays || [], words) + "</section>";
  // CoA's core keeps no achievements for bots (CoaStatusFile.cpp): the card is a player's only, at the bottom.
  const achievementsCard = data.bot || !earned || !earned.count ? "" : '<section class="card"><h2>' + esc(words.achievements) + ' <span class="sub">'
    + esc(words.earned(num(earned.count))) + (earned.points === null ? "" : " · " + esc(words.points(num(earned.points))))
    + "</span></h2>" + achievements + "</section>";
  const events = data.events ? '<section class="card"><h2>' + esc(words.events) + "</h2>" + (data.events.rows.length
    ? '<ul class="sheet-events">' + data.events.rows.map(e => "<li>" + eventLine(e, words) + "</li>").join("") + "</ul>"
    : '<p class="empty">' + esc(words.noEvents) + "</p>")
    + (data.events.from === "origin" ? '<p class="meta">' + esc(words.eventsOrigin) + "</p>" : "") + "</section>" : "";
  const notes = (data.names ? "" : '<p class="armory-note">' + esc(words.noNames) + "</p>")
    + (noIconSource(data.icons) ? '<p class="armory-note">' + esc(words.noIcons) + "</p>" : "");

  host.innerHTML = back + notes
    + '<div class="sheet-head"><span class="sheet-crest">' + esc(data.name.slice(0, 1)) + '</span><div class="sheet-who">'
      + '<h2 class="sheet-name">' + esc(data.title ? data.title.replace("%s", data.name) : data.name) + (data.bot ? ' <span class="badge">' + esc(words.bot) + "</span>" : "") + "</h2>"
      + '<div class="meta">' + factionDot(data.faction) + esc(words.level) + " " + data.level + " · " + characterLine(data)
      + (data.guild ? " · &lt;" + esc(data.guild) + "&gt;" : "") + (data.hours === undefined ? "" : " · " + esc(words.hoursPlayed(num(data.hours))))
      + (data.bot && data.zone ? " · " + esc(data.zone) : "") + "</div>"
      + (Object.keys(data.arena || {}).length ? '<div class="meta">' + ["1v1", "2v2", "3v3"].filter(k => data.arena[k]).map(k => esc(words.arenaRating(k, num(data.arena[k].rating), num(data.arena[k].wins), num(data.arena[k].games)))).join(" · ") + "</div>" : "")
      + '<div class="meta">' + enchantedLine + "</div></div>"
      + '<div class="sheet-ilvl"><b>' + data.itemLevel + "</b><span>" + esc(words.avgItemLevel) + "</span></div>"
      + (popup ? '<a class="btn small" href="#armory/' + esc(encodeURIComponent(data.name)) + '" data-sheet-page>'
        + esc(words.fullPage) + "</a>"
        : '<button class="btn small" type="button" data-sheet-copy>' + esc(words.copyLink) + "</button>")
      + (data.bot && data.online ? '<button class="btn small" type="button" data-sheet-see>' + esc(words.seeOnMap) + "</button>" : "")
    + "</div>"
    + '<section class="card doll"><div class="doll-side">' + DOLL_LEFT.map(s => tile(s, "left")).join("") + "</div>"
      + '<div class="doll-middle"><h3 class="stats-head"><span>' + esc(words.statsTitle) + "</span>" + goldNow + "</h3>" + stats + '<p class="meta">'
      + esc(data.stats.source === "saved" ? words.statsSaved : words.statsGear) + "</p></div>"
      + '<div class="doll-side right">' + DOLL_RIGHT.map(s => tile(s, "right")).join("") + "</div>"
      + '<div class="doll-bottom">' + DOLL_BOTTOM.map(s => tile(s, "left")).join("") + "</div></section>"
    + '<p class="meta">' + esc(words.originHelp) + "</p>"
    + '<div class="grid two">' + (data.skills ? '<section class="card"><h2>' + esc(words.professions) + "</h2>" + skills + "</section>" : "")
      + events + "</div>"
    + enchanterPart(data.enchanting, words)
    + (achievementsCard ? '<div class="grid two">' + gold + achievementsCard + "</div>" : gold)
    + (popup ? "" : armoryHow("sheet")) + '<div class="item-tip" hidden></div>';

  const copy = host.querySelector("[data-sheet-copy]");
  if (copy) copy.addEventListener("click", event => {
    const link = location.origin + location.pathname + "#armory/" + encodeURIComponent(data.name);
    if (navigator.clipboard) navigator.clipboard.writeText(link).then(() => { event.target.textContent = words.linkCopied; }, () => {});
  });
  const page = host.querySelector("[data-sheet-page]");
  if (page) page.addEventListener("click", closeArmoryPopup);
  const see = host.querySelector("[data-sheet-see]");
  if (see) see.addEventListener("click", () => { closeArmoryPopup(); location.hash = "#world"; setFocus(data.name); });
  for (const img of host.querySelectorAll(".gear-icon img")) {
    img.addEventListener("error", () => {
      // Not in the local client: try the web once (if allowed); not there either (a custom CoA icon): the frame.
      const web = ZAMIMG(img.dataset.iconName);
      if ((data.icons || {}).web && img.getAttribute("src") !== web) { img.src = web; return; }
      img.parentNode.classList.remove("has-icon");
      img.replaceWith(document.createTextNode(img.dataset.initials));
    });
  }
  const tip = host.querySelector(".item-tip");
  const show = node => {
    const piece = bySlot[node.dataset.slot];
    if (!piece) return;
    tip.innerHTML = itemTipHtml(piece, words.slots[piece.slot]);
    tip.hidden = false;
    const box = node.getBoundingClientRect(), holder = host.getBoundingClientRect();
    const left = node.classList.contains("right") ? box.left - holder.left - tip.offsetWidth - 8 : box.right - holder.left + 8;
    tip.style.left = Math.max(0, Math.min(left, holder.width - tip.offsetWidth)) + "px";
    tip.style.top = (box.top - holder.top) + "px";
  };
  for (const node of host.querySelectorAll(".gear-slot[data-slot]")) {
    node.addEventListener("mouseenter", () => show(node));
    node.addEventListener("focus", () => show(node));
    node.addEventListener("mouseleave", () => { tip.hidden = true; });
    node.addEventListener("blur", () => { tip.hidden = true; });
  }
}

// The Armory sheet in a window over the Bots page, opened by the Armory button of a row: the same sheet as
// #armory/Name, without leaving the list. Escape, the close button or a click outside closes it.
function openArmoryPopup(name) {
  let dialog = document.getElementById("armoryPopup");
  if (!dialog) {
    dialog = document.createElement("dialog");
    dialog.id = "armoryPopup";
    dialog.className = "armory-popup";
    dialog.innerHTML = '<button class="btn small armory-popup-close" type="button" aria-label="Close">✕</button>'
      + '<div class="armory-popup-body"></div>';
    dialog.querySelector(".armory-popup-close").addEventListener("click", closeArmoryPopup);
    dialog.addEventListener("click", event => { if (event.target === dialog) closeArmoryPopup(); });
    document.body.appendChild(dialog);
  }
  const body = dialog.querySelector(".armory-popup-body");
  body.dataset.sheet = name;
  renderCharacter(name, body);
  if (!dialog.open) dialog.showModal();
}

function closeArmoryPopup() {
  const dialog = document.getElementById("armoryPopup");
  if (dialog && dialog.open) dialog.close();
}
// Another page (a link, the menu, Back) closes the window: it belongs to the Bots page.
window.addEventListener("hashchange", closeArmoryPopup);

// The item's tooltip, laid out like the game's: name in its quality's colour, then what it gives.
function itemTipHtml(piece, slotWord) {
  const words = AW();
  const lines = ['<div class="tip-name q' + piece.quality + '">' + esc(piece.name) + "</div>",
                 '<div class="tip-ilvl">' + esc(words.itemLevel(piece.itemLevel)) + "</div>",
                 "<div>" + esc(slotWord) + "</div>"];
  if (piece.damage) {
    const dps = (piece.damage[0] + piece.damage[1]) / 2 / (piece.speed || 1);
    lines.push('<div class="tip-row"><span>' + esc(words.damageRange(piece.damage[0], piece.damage[1])) + "</span><span>"
      + esc(words.speed(piece.speed.toFixed(2))) + "</span></div>", "<div>" + esc(words.dps(one(dps))) + "</div>");
  }
  if (piece.armor) lines.push("<div>" + esc(words.armorValue(piece.armor)) + "</div>");
  for (const stat of piece.stats) lines.push('<div class="tip-stat">+' + stat.value + " " + esc(stat.name) + "</div>");
  if (piece.enchant) lines.push('<div class="tip-green">' + esc(piece.enchant) + "</div>");
  if (piece.enchant && piece.enchantedBy) lines.push('<div class="tip-origin">' + esc(words.enchantedBy(piece.enchantedBy)) + "</div>");
  for (const gem of piece.gems) lines.push('<div class="tip-gem">◆ ' + esc(gem) + "</div>");
  if (piece.requiredLevel > 1) lines.push("<div>" + esc(words.requires(piece.requiredLevel)) + "</div>");
  if (piece.origin) lines.push('<div class="tip-origin">' + esc(originWord(piece, words)) + "</div>");
  if (piece.origin === "pvplikely" && words.pvpLikelyHelp) lines.push('<div class="meta">' + esc(words.pvpLikelyHelp) + "</div>");
  return lines.join("");
}

// An enchanter's part (CoA Bots 3.3.1): the formulas no trainer teaches that it knows, the last orders it served.
function enchanterPart(part, words) {
  if (!part) return "";
  const formulas = part.rare.length ? '<ul class="sheet-events">' + part.rare.map(f => '<li><b class="gear-name q' + f.quality + '">[' + esc(f.name) + "]</b></li>").join("") + "</ul>"
    : '<p class="empty">' + esc(words.enchNoFormula) + "</p>";
  const orders = part.orders === null ? "" : '<h3 class="later">' + esc(words.enchOrders) + "</h3>" + (part.orders.length ? '<ul class="sheet-events">' + part.orders.map(o =>
    '<li><span class="meta">' + esc(shortDate(o.at)) + "</span> " + words.enchFor(esc(o.enchant), '<b class="gear-name q' + o.quality + '">[' + esc(o.name) + "]</b>",
      o.customer ? '<a href="#armory/' + esc(encodeURIComponent(o.customer)) + '">' + esc(o.customer) + "</a>" : "?") + (o.fee ? ' <span class="meta">· ' + coins(o.fee) + "</span>" : "") + "</li>").join("") + "</ul>"
    : '<p class="empty">' + esc(words.enchNoOrder) + "</p>");
  return '<section class="card"><h2>' + esc(words.enchanting) + ' <span class="sub">' + esc(words.enchSkill(part.skill)) + "</span></h2>"
    + '<div class="grid two"><div><h3>' + esc(words.enchFormulas) + " · " + part.rare.length + "</h3>" + formulas + "</div><div>" + orders + "</div></div></section>";
}

// The piece's origin in words: its maker or giver named, "Not tracked" for a white or grey piece with no note.
function originWord(piece, words) {
  if (piece.origin === "unknown" && piece.quality < 2) return (words.origin || {}).untracked || "";
  if (piece.origin === "crafted" && piece.crafter) return words.craftedBy(piece.crafter);
  if (piece.origin === "gift" && piece.giver) return words.giftFrom(piece.giver);
  return (words.origin || {})[piece.origin] || piece.origin || "";
}

// dashboard.js drew its first page before this file was loaded.
if (PAGE === "armory") renderArmory();
