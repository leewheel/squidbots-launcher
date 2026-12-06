/* Minds: CoA Mind (CoA Bots 3.4), bots that answer players with the player's own language model (Ollama).
 * The page connects and configures only: the player installs Ollama and his models. Private page (never in the
 * public copy). Server side: webapp/minds.py, GET /api/minds and POST /api/minds/{test,settings,reload,forget}. */
/* The bots' language flags, shared by Minds, the Chat page's setting (dashboard.js) and the alts (alts.js). */
// -1 (the server's default, "the game client") is English: the client exists in English only (user, 02/12)
const botLangShown = value => (value === "-1" ? "0" : String(value));
// Small flags drawn here (no image pack): BotTextLocale values, and the alts' en / fr / es
const BOT_FLAGS = {
  // English: the United States flag (user, 02/12 16:28), drawn here: 13 stripes, the canton with dots for the stars
  "0": '<rect width="60" height="40" fill="#b22234"/><path d="M0 4.62H60M0 10.8H60M0 16.9H60M0 23.1H60M0 29.2H60M0 35.4H60" stroke="#fff" stroke-width="3.08"/>'
    + '<rect width="24" height="21.54" fill="#3c3b6e"/><g fill="#fff"><circle cx="2.4" cy="2.2" r="1"/><circle cx="7.2" cy="2.2" r="1"/><circle cx="12" cy="2.2" r="1"/><circle cx="16.8" cy="2.2" r="1"/><circle cx="21.6" cy="2.2" r="1"/><circle cx="4.8" cy="5.6" r="1"/><circle cx="9.6" cy="5.6" r="1"/><circle cx="14.4" cy="5.6" r="1"/><circle cx="19.2" cy="5.6" r="1"/><circle cx="2.4" cy="9" r="1"/><circle cx="7.2" cy="9" r="1"/><circle cx="12" cy="9" r="1"/><circle cx="16.8" cy="9" r="1"/><circle cx="21.6" cy="9" r="1"/><circle cx="4.8" cy="12.4" r="1"/><circle cx="9.6" cy="12.4" r="1"/><circle cx="14.4" cy="12.4" r="1"/><circle cx="19.2" cy="12.4" r="1"/><circle cx="2.4" cy="15.8" r="1"/><circle cx="7.2" cy="15.8" r="1"/><circle cx="12" cy="15.8" r="1"/><circle cx="16.8" cy="15.8" r="1"/><circle cx="21.6" cy="15.8" r="1"/><circle cx="4.8" cy="19.2" r="1"/><circle cx="9.6" cy="19.2" r="1"/><circle cx="14.4" cy="19.2" r="1"/><circle cx="19.2" cy="19.2" r="1"/></g>',
  "2": '<rect width="20" height="40" fill="#0055a4"/><rect x="20" width="20" height="40" fill="#fff"/><rect x="40" width="20" height="40" fill="#ef4135"/>',
  "6": '<rect width="60" height="40" fill="#aa151b"/><rect y="10" width="60" height="20" fill="#f1bf00"/>',
};
const FLAG_OF_LANG = { en: "0", fr: "2", es: "6" };
function botFlag(value) {
  const art = BOT_FLAGS[FLAG_OF_LANG[value] || value];
  return '<svg class="bot-flag" viewBox="0 0 60 40" width="18" height="12" aria-hidden="true"' + (art ? "" : ' style="visibility:hidden"') + ">" + (art || "") + "</svg>";
}
// a select marked data-bot-flag keeps the flag just before it in step with its value
document.addEventListener("change", event => {
  const select = event.target;
  if (!select.matches || !select.matches("select[data-bot-flag]")) return;
  const flag = select.previousElementSibling;
  if (flag && flag.classList.contains("bot-flag")) flag.outerHTML = botFlag(select.value);
});

const MINDS_WORDS = {
  en: {
    intro: "Bots that answer the players who talk to them, with a language model you run yourself in Ollama. "
      + "Install Ollama and a model on this machine or another one of your network; this page only connects and configures.",
    connection: "Connection", address: "Ollama address", test: "Test", testing: "Testing…", testHere: "The address is tested on the server's own page.",
    model: "Model", pickModel: "Test the address to list your models", noModel: "— none: nothing is called —",
    advice: "Pick the model for your graphics card's memory (the game uses it too), then ollama pull <model> where Ollama runs:",
    tiers: [["8-12 GB", "gemma3n:e4b", "3.4 GB loaded, the default"], ["16 GB or more", "gemma3:12b", "7.5 GB loaded"],
            ["Light", "gemma3:4b", "2.7 GB loaded: a 6 GB card or a weaker PC"]],
    notInstalled: m => m + " is not in this Ollama: the usual lines answer alone. ollama pull " + m,
    found: (n, ms) => n + " model" + (n === 1 ? "" : "s") + " found (" + ms + " ms)", noModels: "Ollama answers, but has no model yet: ollama pull <model>",
    notLocal: "This address is not this machine: what the players say to the bots goes to it over your network.",
    settings: "Settings", save: "Save", saving: "Saving…", saved: "Saved in playerbots.conf.",
    savedRealm: "Saved in playerbots.conf and in the realm's settings, which the launcher applies at every start.",
    applyNow: "Apply now (.coamind reload)", applied: "Applied by the world.",
    whenApplied: "Taken at the next start of the world, or at once with Apply now.",
    noConsole: "The world console is turned off in dashboard.json: settings are taken at the next start.",
    stopped: "The world is stopped: settings are taken when it starts.",
    noFile: "No playerbots.conf found for this realm.",
    state: "Now", stateEmpty: "Nothing to show yet: CoA Mind is off, the world is stopped, or CoA Bots is older than 3.4.",
    reachable: "Ollama answers", unreachable: "Ollama does not answer", answers: "Answers", p50: "Typical answer", p95: "Slow answers (95%)",
    queued: "Waiting now", refused: "Turned away", fallback: "Usual lines instead", talks: "Talks now", memories: "Memories",
    causes: { timeout: "too slow", http: "Ollama error", filter: "filtered", queue: "queue full" },
    log: "Last conversations", logOff: "Conversations are not shown (Show the conversations here: off).",
    memory: "What the bots remember", memoryHelp: d => "Read only. A memory is forgotten after " + d + " days without meeting. "
      + "Players can also ask a bot to forget them in game (.mind forget, or whisper “forget me”).",
    player: "Player", bot: "Bot", met: "Met", last: "Last time", summary: "What it knows",
    refresh: "Refresh", refreshed: t => "updated at " + t,
    unchanged: "Nothing changed.", seenOnly: "crossed paths, never talked", bankOnly: "the usual lines answer alone until Ollama answers again",
    events: { dungeon: "dungeon together", rez: "resurrected", duel_won: "duel won", duel_lost: "duel lost", order: "order" },
    filter: "Player name", show: "Show", all: "All", more: "More", noMemory: "No memory yet.",
    noTable: "No memory table yet: it comes with CoA Bots 3.4.", memoryError: "The memory could not be read:",
    forget: "Erase", forgetAll: "Erase all this player's memories",
    confirmOne: (b, p) => "Erase what " + b + " remembers of " + p + "?", confirmAll: p => "Erase what every bot remembers of " + p + "?",
    on: "on", off: "off", ms: " ms",
  },
  fr: {
    intro: "Des bots qui répondent aux joueurs qui leur parlent, avec un modèle de langage que tu fais tourner toi-même dans Ollama. "
      + "Installe Ollama et un modèle sur cette machine ou une autre de ton réseau ; cette page ne fait que la connexion et les réglages.",
    connection: "Connexion", address: "Adresse d’Ollama", test: "Tester", testing: "Test…", testHere: "L’adresse se teste sur la page du serveur lui-même.",
    model: "Modèle", pickModel: "Teste l’adresse pour lister tes modèles", noModel: "— aucun : rien n’est appelé —",
    advice: "Choisis le modèle selon la mémoire de ta carte graphique (le jeu s’en sert aussi), puis ollama pull <modèle> là où tourne Ollama :",
    tiers: [["8-12 Go", "gemma3n:e4b", "3,4 Go chargé, par défaut"], ["16 Go et plus", "gemma3:12b", "7,5 Go chargé"],
            ["Léger", "gemma3:4b", "2,7 Go chargé : carte de 6 Go ou PC plus faible"]],
    notInstalled: m => m + " n’est pas dans cet Ollama : les phrases habituelles répondent seules. ollama pull " + m,
    found: (n, ms) => n + " modèle" + (n === 1 ? "" : "s") + " trouvé" + (n === 1 ? "" : "s") + " (" + ms + " ms)", noModels: "Ollama répond mais n’a encore aucun modèle : ollama pull <modèle>",
    notLocal: "Cette adresse n’est pas cette machine : ce que les joueurs disent aux bots y part par ton réseau.",
    settings: "Réglages", save: "Enregistrer", saving: "Enregistrement…", saved: "Enregistré dans playerbots.conf.",
    savedRealm: "Enregistré dans playerbots.conf et dans les réglages du royaume, que le launcher applique à chaque démarrage.",
    applyNow: "Appliquer maintenant (.coamind reload)", applied: "Appliqué par le monde.",
    whenApplied: "Pris au prochain démarrage du monde, ou tout de suite avec Appliquer maintenant.",
    noConsole: "La console du monde est coupée dans dashboard.json : les réglages sont pris au prochain démarrage.",
    stopped: "Le monde est arrêté : les réglages seront pris à son démarrage.",
    noFile: "Aucun playerbots.conf trouvé pour ce royaume.",
    state: "En ce moment", stateEmpty: "Rien à montrer pour l’instant : CoA Mind est coupé, le monde est arrêté, ou CoA Bots est plus ancien que la 3.4.",
    reachable: "Ollama répond", unreachable: "Ollama ne répond pas", answers: "Réponses", p50: "Réponse typique", p95: "Réponses lentes (95 %)",
    queued: "En attente", refused: "Refusées", fallback: "Phrases habituelles à la place", talks: "Conversations", memories: "Souvenirs",
    causes: { timeout: "trop lent", http: "erreur d’Ollama", filter: "filtrée", queue: "file pleine" },
    log: "Dernières conversations", logOff: "Les conversations ne sont pas affichées (Montrer les conversations ici : non).",
    memory: "Ce dont les bots se souviennent", memoryHelp: d => "Lecture seule. Un souvenir est oublié après " + d + " jours sans se croiser. "
      + "Un joueur peut aussi demander à un bot de l’oublier en jeu (.mind forget, ou chuchoter « oublie-moi »).",
    player: "Joueur", bot: "Bot", met: "Rencontres", last: "Dernière fois", summary: "Ce qu’il sait",
    refresh: "Actualiser", refreshed: t => "mis à jour à " + t,
    unchanged: "Rien n’a changé.", seenOnly: "croisé, jamais parlé", bankOnly: "les phrases habituelles répondent seules jusqu’à ce qu’Ollama réponde",
    events: { dungeon: "donjon ensemble", rez: "ressuscité", duel_won: "duel gagné", duel_lost: "duel perdu", order: "commande" },
    filter: "Nom du joueur", show: "Afficher", all: "Tous", more: "Plus", noMemory: "Aucun souvenir pour l’instant.",
    noTable: "Pas encore de table de souvenirs : elle arrive avec CoA Bots 3.4.", memoryError: "Lecture des souvenirs impossible :",
    forget: "Effacer", forgetAll: "Effacer tous les souvenirs de ce joueur",
    confirmOne: (b, p) => "Effacer ce dont " + b + " se souvient de " + p + " ?", confirmAll: p => "Effacer ce dont tous les bots se souviennent de " + p + " ?",
    on: "oui", off: "non", ms: " ms",
  },
  zh: {
    intro: "让机器人能回答跟它说话的玩家：用的是你自己在 Ollama 里跑的本地模型。"
      + "先在这台机器或局域网里另一台机器上装好 Ollama 和模型；这一页只负责连接与配置。",
    connection: "连接", address: "Ollama 地址", test: "测试", testing: "测试中……",
    model: "模型", pickModel: "先测试地址，才能列出可用模型", noModel: "— 不选：不调用任何模型 —",
    advice: "按显卡显存挑模型（游戏也要用显存），然后在跑 Ollama 的机器上执行 ollama pull <模型名>：",
    tiers: [["8-12 GB", "gemma3n:e4b", "加载后占 3.4 GB，默认"], ["16 GB 以上", "gemma3:12b", "加载后占 7.5 GB"],
            ["轻量", "gemma3:4b", "加载后占 2.7 GB：适合 6 GB 显卡或较弱机器"]],
    notInstalled: m => m + " 不在这个 Ollama 里：只能用台词库回答。请执行 ollama pull " + m,
    found: (n, ms) => "找到 " + n + " 个模型（" + ms + " 毫秒）", noModels: "Ollama 有响应，但还没有模型：请执行 ollama pull <模型名>",
    notLocal: "这个地址不是本机：玩家对机器人说的话会经网络发到那台机器上。",
    settings: "设置", save: "保存", saving: "保存中……", saved: "已写入 playerbots.conf。",
    savedRealm: "已写入 playerbots.conf 和该国度设置，启动器每次启动时都会套用。",
    applyNow: "立即生效（.coamind reload）", applied: "世界服务器已套用。",
    whenApplied: "下次世界服务器启动时生效，或点「立即生效」马上套用。",
    noConsole: "dashboard.json 里关掉了世界控制台：设置将在下次启动时生效。",
    stopped: "世界服务器已停止：设置会在它启动时生效。",
    noFile: "没找到这个国度的 playerbots.conf。",
    state: "当前状态", stateEmpty: "暂时没有数据：CoA Mind 未开启、世界服务器已停止，或 CoA Bots 版本低于 3.4。",
    reachable: "Ollama 有响应", unreachable: "Ollama 无响应", answers: "回答次数", p50: "典型耗时", p95: "慢回答（95% 分位）",
    queued: "当前排队", refused: "被拒绝", fallback: "改用台词库", talks: "当前对话数", memories: "记忆条数",
    causes: { timeout: "太慢超时", http: "Ollama 报错", filter: "被过滤", queue: "队列已满" },
    log: "最近对话", logOff: "不显示对话内容（「在这里显示对话」为关闭）。",
    memory: "机器人记住的东西", memoryHelp: d => "只读。超过 " + d + " 天没有再见面的记忆会被遗忘。"
      + "玩家也可以在游戏里让机器人忘掉自己（.mind forget，或私聊说「forget me」）。",
    player: "玩家", bot: "机器人", met: "见面次数", last: "最后一次", summary: "它知道的",
    refresh: "刷新", refreshed: t => "更新于 " + t,
    unchanged: "没有变化。", seenOnly: "只是擦肩而过，没说过话", bankOnly: "Ollama 恢复前只用台词库回答",
    events: { dungeon: "一起打副本", rez: "被复活", duel_won: "决斗获胜", duel_lost: "决斗落败", order: "订单" },
    filter: "玩家名字", show: "查看", all: "全部", more: "更多", noMemory: "还没有记忆。",
    noTable: "还没有记忆表：需要 CoA Bots 3.4 才会创建。", memoryError: "读取记忆失败：",
    forget: "抹除", forgetAll: "抹除这个玩家的全部记忆",
    confirmOne: (b, p) => "抹除 " + b + " 关于 " + p + " 的记忆？", confirmAll: p => "抹除所有机器人关于 " + p + " 的记忆？",
    on: "开启", off: "关闭", ms: " 毫秒",
  },
};
// CoA Bots 3.4.2 raid chatter, the names of webapp/minds.py RAID_CHATTER_MIN / MAX (one line each to change)
const MINDS_RAID_MIN = "AiPlayerbot.CoaMind.RaidChatterMinMinutes", MINDS_RAID_MAX = "AiPlayerbot.CoaMind.RaidChatterMaxMinutes";
// The settings' own labels stay in English in the file (webapp/minds.py); the French page has its own.
const MINDS_LABELS_FR = {
  "AiPlayerbot.CoaMind.Enable": "CoA Mind activé", "AiPlayerbot.CoaMind.TimeoutMs": "Attente la plus longue (ms)",
  "AiPlayerbot.CoaMind.Workers": "Réponses écrites en même temps", "AiPlayerbot.CoaMind.QueueMax": "Questions en attente au plus",
  "AiPlayerbot.CoaMind.MaxTurns": "Échanges gardés dans une conversation", "AiPlayerbot.CoaMind.EndMinutes": "Fin d’une conversation après (minutes de silence)",
  "AiPlayerbot.CoaMind.MemoryDays": "Souvenirs gardés (jours)", "AiPlayerbot.CoaMind.Temperature": "Température",
  "AiPlayerbot.CoaMind.NumPredict": "Réponse la plus longue (tokens)", "AiPlayerbot.CoaMind.NumCtx": "Contexte du modèle (tokens)",
  "AiPlayerbot.CoaMind.LogConversations": "Montrer les conversations ici",
  "AiPlayerbot.CoaMind.KeepAliveMinutes": "Libérer la carte graphique après (minutes sans conversation)",  "AiPlayerbot.CoaMind.AltChatter": "Mes alts papotent en groupe de temps en temps",
  "AiPlayerbot.CoaMind.AltChatterMinMinutes": "Papotage des alts : attente la plus courte (minutes)",
  "AiPlayerbot.CoaMind.AltChatterMaxMinutes": "Papotage des alts : attente la plus longue (minutes)",
  "AiPlayerbot.CoaMind.Guild": "Les bots de ma guilde me répondent en /g", "AiPlayerbot.CoaMind.IncludeAlts": "Mes alts parlent avec IA MIND+", "AiPlayerbot.CoaMind.AltPersonality": "Mes alts ont une personnalité",
  "AiPlayerbot.CoaMind.RaidRepliesMax": "Bots qui répondent à une ligne à tout le raid, au plus",
  "AiPlayerbot.CoaMind.RaidRepliesMin": "Bots qui répondent à une ligne à tout le raid, à coup sûr",
  "AiPlayerbot.BotTextLocale": "Langue des bots",
  "AiPlayerbot.CoaMind.RaidChatter": "Les bots papotent en raid de temps en temps", "AiPlayerbot.CoaMind.AltChatterRaid": "Mes alts papotent en raid aussi",
  [MINDS_RAID_MIN]: "Papotage en raid : attente la plus courte (minutes)", [MINDS_RAID_MAX]: "Papotage en raid : attente la plus longue (minutes)",
};
// The help texts in French (webapp/minds.py KEYS has them in English)
const MINDS_HELP_FR = {
  "AiPlayerbot.CoaMind.Enable": "Les bots répondent aux joueurs qui leur parlent avec ton modèle de langage. Désactivé : ils gardent leurs phrases habituelles.",
  "AiPlayerbot.BotTextLocale": "Les bots parlent cette langue partout : leurs phrases habituelles et IA MIND+. Un joueur qui leur écrit dans une autre langue reçoit la réponse dans la sienne.",
  "AiPlayerbot.CoaMind.Url": "Où écoute ton Ollama, en http seulement (le module ne parle pas https). Par défaut, cette machine.",
  "AiPlayerbot.CoaMind.Model": "Un des modèles de ton Ollama (Tester les liste) ; « nom » trouve « nom:latest ». Vide : rien n’est appelé.",
  "AiPlayerbot.CoaMind.KeepAliveMinutes": "Le modèle reste en mémoire vidéo ce temps-là après la dernière ligne, puis Ollama rend la carte au jeu. "
    + "La première ligne d’après le recharge, et une phrase habituelle répond à celle-là.",
  "AiPlayerbot.CoaMind.TimeoutMs": "Au-delà, le bot répond avec une de ses phrases habituelles.",
  "AiPlayerbot.CoaMind.Workers": "Plus de réponses à la fois demandent une machine plus forte pour Ollama.",
  "AiPlayerbot.CoaMind.QueueMax": "Une question au-delà reçoit une phrase habituelle.",
  "AiPlayerbot.CoaMind.MaxTurns": "La part de la conversation en cours donnée au modèle.",
  "AiPlayerbot.CoaMind.MemoryDays": "Ce qu’un bot sait d’un joueur est oublié après ce nombre de jours sans se croiser.",
  "AiPlayerbot.CoaMind.Temperature": "Basse : des réponses posées. Haute : plus variées.",
  "AiPlayerbot.CoaMind.NumCtx": "Plus de contexte demande plus de mémoire sur la machine d’Ollama.",
  "AiPlayerbot.CoaMind.LogConversations": "Les mots des joueurs et les réponses des bots, sur cette page privée seulement. Désactivé par défaut.",
  "AiPlayerbot.CoaMind.Guild": "Les bots de ta guilde répondent à ton canal de guilde ; ils connaissent ton rang.",
  "AiPlayerbot.CoaMind.IncludeAlts": "Tes propres alts de ton groupe parlent avec IA MIND+ comme les bots du royaume (0 : ordres seulement, comme avant).",
  "AiPlayerbot.CoaMind.AltPersonality": "Tes alts ont un côté RP : une humeur, et tes propres mots pour eux (200 caractères), réglés ici.",
  "AiPlayerbot.CoaMind.RaidRepliesMax": "Le plus de bots qui répondent à une ligne de raid ou de champ de bataille à tout le monde (1 : un bot, comme avant).",
  "AiPlayerbot.CoaMind.RaidRepliesMin": "Les bots qui répondent à coup sûr à une ligne de raid à tout le monde, dès 10 membres (dans la limite du maximum).",
  "AiPlayerbot.CoaMind.AltChatter": "En groupe avec tes alts (en raid aussi avec AltChatterRaid), de temps en temps UN alt dit une courte phrase à lui en groupe, "
    + "selon son caractère, dans ta langue : la zone, son niveau, ce que fait le groupe. Jamais en combat, jamais dans la minute de ta propre ligne, "
    + "jamais deux fois de suite le même alt ; modèle froid ou occupé : le tour passe (pas de phrase habituelle). "
    + "Demande IncludeAlts = 1 et AltPersonality = 1.",
  "AiPlayerbot.CoaMind.AltChatterMinMinutes": "L’attente entre deux de ces phrases dans un groupe, tirée chaque fois entre Min et Max minutes (2 à 4 par défaut).",
  "AiPlayerbot.CoaMind.AltChatterMaxMinutes": "L’attente entre deux de ces phrases dans un groupe, tirée chaque fois entre Min et Max minutes (2 à 4 par défaut).",
  "AiPlayerbot.CoaMind.RaidChatter": "En raid, de temps en temps un bot dit une courte phrase à lui. Désactivé : le raid reste calme.",
  "AiPlayerbot.CoaMind.AltChatterRaid": "Le papotage de tes alts continue en raid, en groupe avec leur sous-groupe. Jamais en champ de bataille.",
  [MINDS_RAID_MIN]: "L’attente entre deux de ces phrases dans un raid, tirée chaque fois entre Min et Max minutes (1 à 3 par défaut).",
  [MINDS_RAID_MAX]: "L’attente entre deux de ces phrases dans un raid, tirée chaque fois entre Min et Max minutes (1 à 3 par défaut).",
};
let MINDS_RELOAD_CONFIG = false;   // the bots' default language was saved: "Apply now" sends .reload config too
let MINDS = null, MINDS_MODELS = null, MINDS_TEST = null, MINDS_NOTE = null, MINDS_PLAYER = "", MINDS_OFFSET = 0, mindsTimer = null;

function mindsWords() { return MINDS_WORDS[lang] || MINDS_WORDS.en; }
async function mindsPost(action, body) {
  try {
    const answer = await fetch("/api/minds/" + action, { method: "POST", headers: { "Content-Type": "application/json" }, body: JSON.stringify(body || {}) });
    return Object.assign({ status: answer.status }, await answer.json());
  } catch (error) {
    return { status: 0, error: String(error) };
  }
}
async function loadMinds() {
  const query = "?offset=" + MINDS_OFFSET + (MINDS_PLAYER ? "&player=" + encodeURIComponent(MINDS_PLAYER) : "");
  MINDS = await getJson("/api/minds" + query).catch(error => ({ error: String(error) }));
  MINDS_FRESH = MINDS && !MINDS.error ? new Date() : null;
  renderMinds();
}
function mindsSetting(key) { return ((MINDS && MINDS.settings) || []).find(s => s.key === key) || {}; }

function mindsField(s, w) {
  const label = esc((lang === "fr" && MINDS_LABELS_FR[s.key]) || s.label);
  const helpText = (lang === "fr" && MINDS_HELP_FR[s.key]) || s.help;
  const help = helpText ? '<span class="meta">' + esc(helpText) + "</span>" : "";
  let input;
  if (s.kind === "choice") {
    // -1 shows as English, a value set elsewhere as it is; data-mind-was: Save writes only what the player changed
    const shown = botLangShown(s.value);
    const choices = (s.choices || []).concat((s.choices || []).some(c => c[0] === shown) ? [] : [[shown, shown]]);
    input = '<span class="bot-lang-pick">' + botFlag(shown) + '<select data-mind="' + esc(s.key) + '" data-mind-was="' + esc(shown) + '" data-bot-flag>'
      + choices.map(c => '<option value="' + esc(c[0]) + '"' + (c[0] === shown ? " selected" : "") + ">" + esc(c[1]) + "</option>").join("") + "</select></span>";
  } else if (s.kind === "bool") {
    input = '<select data-mind="' + esc(s.key) + '"><option value="1"' + (s.value === "1" ? " selected" : "") + ">" + esc(w.on)
      + '</option><option value="0"' + (s.value !== "1" ? " selected" : "") + ">" + esc(w.off) + "</option></select>";
  } else {
    const range = s.min != null ? ' min="' + s.min + '" max="' + s.max + '"' : "";
    input = '<input data-mind="' + esc(s.key) + '" type="number"' + range + (s.kind === "float" ? ' step="0.1"' : "")
      + ' value="' + esc(s.value) + '">' + (s.min != null ? ' <span class="meta">' + s.min + " – " + s.max + "</span>" : "");
  }
  return '<label class="mind-field"><b>' + label + "</b>" + input + help + "</label>";
}

function renderMinds() {
  const host = document.getElementById("mindsPage");
  if (!host) return;
  if (typeof LEGENDS_OPEN !== "undefined" && LEGENDS_OPEN) { renderLegends(); return; }   // IA Legends, static/legends.js
  const w = mindsWords();
  // IA Legends (static/legends.js): its button heads the page, even when the rest cannot be read
  const legends = typeof legendsWords === "function"
    ? '<div class="mind-row"><button class="btn" type="button" id="legendsOpen">' + esc(legendsWords().open) + "</button></div>" : "";
  if (!MINDS || MINDS.error) {
    host.innerHTML = legends + '<section class="card"><p class="empty">' + esc((MINDS && MINDS.error) || "…") + "</p></section>";
    return;
  }
  const url = mindsSetting("AiPlayerbot.CoaMind.Url").value || "";
  const model = mindsSetting("AiPlayerbot.CoaMind.Model").value || "";
  // "name" is found as "name:latest" (the module does the same): the option keeps the name the file has, so a Save
  // does not rewrite it, and a model that is not installed stays chosen, with a warning, instead of falling to "none".
  const same = m => m === model || m === model + ":latest";
  const listed = MINDS_MODELS || [];
  const missing = model && MINDS_MODELS && !listed.some(same);
  const models = (model && !listed.some(same) ? [model] : []).concat(listed);
  const test = MINDS_TEST;
  const testLine = !test ? "" : test.ok
    ? '<p class="meta ok">' + esc(test.models.length ? w.found(test.models.length, test.ms) : w.noModels) + "</p>"
      + (test.local ? "" : '<p class="warn">' + esc(w.notLocal) + "</p>")
    : '<p class="warn">' + esc(test.error || "") + "</p>";
  // known false: a key this server does not have yet (before 3.4.2), not shown and never written
  const others = (MINDS.settings || []).filter(s => s.known !== false && !/\.(Url|Model|KeepAliveMinutes)$/.test(s.key));
  const keepAlive = (MINDS.settings || []).filter(s => /\.KeepAliveMinutes$/.test(s.key));
  const when = !MINDS.console ? w.noConsole : !MINDS.running ? w.stopped : w.whenApplied;
  const connection = '<section class="card"><h2>' + esc(w.connection) + '</h2><p class="meta">' + esc(w.intro) + "</p>"
    + '<div class="mind-row"><label class="mind-field"><b>' + esc(w.address) + '</b><input id="mindUrl" type="text" spellcheck="false" value="'
    + esc(url) + '" placeholder="http://127.0.0.1:11434"></label>' + (document.body.classList.contains("shared") ? '<span class="meta">' + esc(w.testHere) + "</span>"
      : '<button class="btn" type="button" id="mindTest">' + esc(w.test) + "</button>") + "</div>"
    + testLine
    + '<label class="mind-field"><b>' + esc(w.model) + '</b><select id="mindModel"><option value="">' + esc(w.noModel) + "</option>"
    + models.map(m => '<option value="' + esc(same(m) ? model : m) + '"' + (same(m) ? " selected" : "") + ">" + esc(m) + "</option>").join("")
    + "</select>" + (MINDS_MODELS ? "" : '<span class="meta">' + esc(w.pickModel) + "</span>") + "</label>"
    + (missing ? '<p class="warn">' + esc(w.notInstalled(model)) + "</p>" : "")
    + '<p class="meta">' + esc(w.advice) + '</p><div class="mind-row mind-tiers">'
    + w.tiers.map(t => '<button class="btn small' + (same(t[1]) ? " active" : "") + '" type="button" data-mind-tier="' + esc(t[1]) + '" title="'
      + esc(t[2]) + '"><b>' + esc(t[0]) + "</b> " + esc(t[1]) + "</button>").join("") + "</div>"
    + (keepAlive.length ? '<div class="mind-grid">' + keepAlive.map(s => mindsField(s, w)).join("") + "</div>" : "") + "</section>";
  const settings = '<section class="card"><h2>' + esc(w.settings) + "</h2>"
    + (MINDS.file ? "" : '<p class="warn">' + esc(w.noFile) + "</p>")
    + '<div class="mind-grid">' + others.map(s => mindsField(s, w)).join("") + "</div>"
    + '<p class="meta">' + esc(when) + "</p>"
    + '<div class="mind-row"><button class="btn" type="button" id="mindSave"' + (MINDS.file ? "" : " disabled") + ">" + esc(w.save) + "</button>"
    + (MINDS.console && MINDS.running ? '<button class="btn small" type="button" id="mindReload">' + esc(w.applyNow) + "</button>" : "")
    + '<span class="meta" id="mindNote">' + esc(MINDS_NOTE || "") + "</span></div></section>";
  host.innerHTML = legends + connection + settings + '<div id="mindAlts"></div>'
    + '<div class="mind-row"><button class="btn small" type="button" id="mindRefresh">' + esc(w.refresh) + "</button>"
    + '<span class="meta" id="mindFresh">' + esc(mindsFreshText(w)) + "</span></div>"
    + '<div id="mindState">' + mindsState(w) + '</div><div id="mindMemory">' + mindsMemory(w) + "</div>";
  if (typeof renderAlts === "function") { if (ALTS) renderAlts(); else loadAlts(); }   // static/alts.js
}

let MINDS_FRESH = null;   // when the state and the memory were last read
function mindsFreshText(w) {
  return MINDS_FRESH ? w.refreshed(MINDS_FRESH.toLocaleTimeString()) : "";
}

// The state card (with the conversations' journal) and the memory card, read again: every 15 s and with the Refresh
// button. The settings are left as they are (what is being typed stays); the memory card waits for the next round
// while its filter has the focus, and keeps its page ("More": the same offset, the same player).
async function refreshMinds(force) {
  if (!MINDS || MINDS.error || PAGE !== "minds") return;
  const fresh = await getJson("/api/minds?offset=" + MINDS_OFFSET + (MINDS_PLAYER ? "&player=" + encodeURIComponent(MINDS_PLAYER) : "")).catch(() => null);
  const state = document.getElementById("mindState"), memory = document.getElementById("mindMemory");
  if (!fresh || fresh.error || !state || PAGE !== "minds") return;
  const w = mindsWords();
  MINDS.status = fresh.status;
  state.innerHTML = mindsState(w);
  const typing = document.activeElement && document.activeElement.id === "mindPlayer";
  if (memory && fresh.memory && (force || !typing)) {
    MINDS.memory = fresh.memory;
    MINDS.console = fresh.console;
    MINDS.running = fresh.running;
    memory.innerHTML = mindsMemory(w);
  }
  MINDS_FRESH = new Date();
  const note = document.getElementById("mindFresh");
  if (note) note.textContent = mindsFreshText(w);
}

function mindsState(w) {
  const s = MINDS.status;
  if (!s) return '<section class="card"><h2>' + esc(w.state) + '</h2><p class="empty">' + esc(w.stateEmpty) + "</p></section>";
  const fb = s.fallback || {};
  // counts only (the server keeps the numbers); the filter's detail by list, when the module gives it
  const filters = s.filters || {};
  const filterText = Object.keys(filters).filter(k => filters[k]).map(k => k + " " + num(filters[k])).join(", ");
  const fbText = Object.keys(fb).filter(k => typeof fb[k] === "number" && fb[k])
    .map(k => (w.causes[k] || k) + " " + num(fb[k]) + (k === "filter" && filterText ? " : " + filterText : "")).join(" · ");
  const fbTotal = Object.values(fb).reduce((a, b) => a + (typeof b === "number" ? b : 0), 0);
  const tiles = [
    [s.reachable ? w.reachable : w.unreachable, s.pingMs != null ? num(s.pingMs) + w.ms : "–",
      s.reachable ? s.model || "" : (s.lastError ? s.lastError + " · " : "") + w.bankOnly],
    [w.answers, num(s.answers || 0), ""], [w.p50, s.p50 != null ? num(s.p50) + w.ms : "–", ""], [w.p95, s.p95 != null ? num(s.p95) + w.ms : "–", ""],
    [w.queued, num(s.queued || 0), w.refused + " " + num(s.refused || 0)], [w.fallback, num(fbTotal), fbText],
    [w.talks, num(s.talks || 0), ""], [w.memories, num(s.memories || 0), ""],
  ];
  const log = mindsSetting("AiPlayerbot.CoaMind.LogConversations").value === "1"
    ? (s.log || []).slice().reverse().map(l => '<li><span class="meta">' + esc(ago(l.at)) + "</span> <b>" + esc(l.player) + "</b> " + esc(l.line)
      + '<br><span class="meta">→ ' + esc(l.bot) + "</span> " + esc(l.say) + "</li>").join("")
    : "";
  return '<section class="card"><h2>' + esc(w.state) + ' <span class="sub ' + (s.reachable ? "ok" : "bad") + '">' + esc(s.model || "") + "</span></h2>"
    + '<div class="figures mind-figures">' + tiles.map(t => '<div class="figure"><div class="label">' + esc(t[0]) + '</div><div class="value">'
      + esc(t[1]) + '</div><div class="foot">' + esc(t[2] || "") + "</div></div>").join("") + "</div>"
    + "<h3>" + esc(w.log) + "</h3>" + (log ? '<ul class="events mind-log">' + log + "</ul>" : '<p class="meta">' + esc(w.logOff) + "</p>") + "</section>";
}

function mindsMemory(w) {
  const m = MINDS.memory || { rows: [] };
  const days = m.days || mindsSetting("AiPlayerbot.CoaMind.MemoryDays").value || 30;
  const canErase = MINDS.console && MINDS.running;
  const rows = (m.rows || []).map(r => "<tr><td><b>" + esc(r.player) + "</b></td><td>" + esc(r.bot) + '</td><td class="r">' + num(r.met)
    + '</td><td class="nowrap">' + esc(ago(r.last)) + "</td><td>" + (r.met ? esc(r.summary) : '<span class="meta">' + esc(w.seenOnly) + "</span>")
    + (r.facts.length ? '<br><span class="meta">' + r.facts.map(esc).join(" · ") + "</span>" : "")
    + ((r.events || []).length ? '<br><span class="meta mind-events">' + r.events.map(e => esc((w.events[e.kind] || e.kind) + (e.detail ? " " + e.detail : ""))).join(" · ") + "</span>" : "")
    + "</td><td>" + (canErase ? '<button class="btn small" type="button" data-mind-forget="' + esc(r.player) + '" data-mind-bot="' + esc(r.bot) + '">' + esc(w.forget) + "</button>" : "")
    + "</td></tr>").join("");
  const empty = m.missing ? w.noTable : m.error ? w.memoryError + " " + m.error : w.noMemory;
  return '<section class="card"><h2>' + esc(w.memory) + '</h2><p class="meta">' + esc(w.memoryHelp(days)) + "</p>"
    + '<form class="mind-row" id="mindFilter"><input id="mindPlayer" type="text" placeholder="' + esc(w.filter) + '" value="' + esc(MINDS_PLAYER) + '">'
    + '<button class="btn small" type="submit">' + esc(w.show) + "</button>"
    + (MINDS_PLAYER ? '<button class="btn small" type="button" id="mindAll">' + esc(w.all) + "</button>" : "")
    + (MINDS_PLAYER && canErase && (m.rows || []).length ? '<button class="btn small" type="button" data-mind-forget="' + esc(MINDS_PLAYER) + '">' + esc(w.forgetAll) + "</button>" : "")
    + "</form>"
    + (rows ? '<table class="mind-memory"><thead><tr><th>' + esc(w.player) + "</th><th>" + esc(w.bot) + '</th><th class="r">' + esc(w.met) + "</th><th>" + esc(w.last)
      + "</th><th>" + esc(w.summary) + "</th><th></th></tr></thead><tbody>" + rows + "</tbody></table>" : '<p class="empty">' + esc(empty) + "</p>")
    + (m.more ? '<button class="btn small" type="button" id="mindMore">' + esc(w.more) + "</button>" : "") + "</section>";
}

function mindsNote(text) {
  MINDS_NOTE = text;
  const node = document.getElementById("mindNote");
  if (node) node.textContent = text;
}

document.addEventListener("click", async event => {
  if (PAGE !== "minds") return;
  const w = mindsWords();
  const target = event.target;
  if (target.id === "mindTest") {
    target.disabled = true;
    target.textContent = w.testing;
    MINDS_TEST = await mindsPost("test", { url: document.getElementById("mindUrl").value });
    if (MINDS_TEST.ok) MINDS_MODELS = MINDS_TEST.models;
    renderMinds();
  } else if (target.id === "mindSave") {
    const changes = {};
    const edited = (key, value) => { if (String(value).trim() !== String(mindsSetting(key).value ?? "")) changes[key] = value; };
    for (const node of document.querySelectorAll("[data-mind]")) {
      if (node.dataset.mindWas === undefined) edited(node.dataset.mind, node.value);
      else if (node.value !== node.dataset.mindWas) changes[node.dataset.mind] = node.value;
    }
    edited("AiPlayerbot.CoaMind.Url", document.getElementById("mindUrl").value);
    edited("AiPlayerbot.CoaMind.Model", document.getElementById("mindModel").value);
    if (!Object.keys(changes).length) { mindsNote(w.unchanged); return; }
    target.disabled = true;
    mindsNote(w.saving);
    const result = await mindsPost("settings", { changes });
    if (!result.errors && !result.error && "AiPlayerbot.BotTextLocale" in changes) MINDS_RELOAD_CONFIG = true;
    await loadMinds();
    mindsNote(result.errors ? Object.entries(result.errors).map(([k, v]) => k.replace("AiPlayerbot.CoaMind.", "") + ": " + v).join(" · ")
      : result.error || (MINDS.launcher ? w.savedRealm : w.saved));
  } else if (target.closest("[data-mind-tier]")) {
    // a tier only chooses the model in the list: Save writes it, like any other change
    const model = target.closest("[data-mind-tier]").dataset.mindTier, select = document.getElementById("mindModel");
    const known = [...select.options].find(o => o.value === model || o.textContent === model || o.textContent === model + ":latest");
    if (known) select.value = known.value;
    else { select.add(new Option(model, model)); select.value = model; }
    for (const node of document.querySelectorAll("[data-mind-tier]")) node.classList.toggle("active", node.dataset.mindTier === model);
  } else if (target.id === "mindReload") {
    target.disabled = true;
    const result = await mindsPost("reload", MINDS_RELOAD_CONFIG ? { config: true } : {});
    if (!result.error) MINDS_RELOAD_CONFIG = false;
    mindsNote(result.error || result.answer || w.applied);
    target.disabled = false;
  } else if (target.dataset.mindForget) {
    const player = target.dataset.mindForget, bot = target.dataset.mindBot || "";
    if (!window.confirm(bot ? w.confirmOne(bot, player) : w.confirmAll(player))) return;
    target.disabled = true;
    const result = await mindsPost("forget", { player, bot });
    await loadMinds();
    mindsNote(result.error || result.answer || "");
  } else if (target.id === "mindAll") {
    MINDS_PLAYER = "";
    MINDS_OFFSET = 0;
    loadMinds();
  } else if (target.id === "mindRefresh") {
    target.disabled = true;
    await refreshMinds(true);
    target.disabled = false;
  } else if (target.id === "mindMore") {
    MINDS_OFFSET += 50;
    loadMinds();
  }
});
document.addEventListener("submit", event => {
  if (event.target.id !== "mindFilter") return;
  event.preventDefault();
  MINDS_PLAYER = document.getElementById("mindPlayer").value.trim();
  MINDS_OFFSET = 0;
  loadMinds();
});
// The state while the page is shown: every 15 s (the module writes mind.json every 10 s while it is watched).
function showMindsPage(page) {
  clearInterval(mindsTimer);
  if (page !== "minds") {
    if (typeof LEGENDS_OPEN !== "undefined") LEGENDS_OPEN = false;   // IA Legends stays open through a language change
    return;
  }
  MINDS_NOTE = null;
  if (typeof ALTS !== "undefined") ALTS = null;   // the alts' card reads its table again
  loadMinds();
  mindsTimer = setInterval(() => { if (!document.hidden) refreshMinds(false); }, 15000);
}
document.getElementById("langButton").addEventListener("click", () => { if (PAGE === "minds") renderMinds(); });   // or IA Legends
showMindsPage(PAGE);
