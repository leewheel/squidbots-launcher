/* Alts' personality (CoA Bots 3.5, IA MIND+): a mood and a few words of role play for each of the player's own
 * characters when they play as his bots (AiPlayerbot.CoaMind.IncludeAlts). A card of the Minds page.
 * Server side: webapp/altrp.py, GET /api/alts and POST /api/alts/{edit,auto,off,lang}. Private page (never in the public copy).
 * Everything here is player text that ends up in a prompt: always esc(), never innerHTML of a raw value. */
const ALTS_WORDS = {
  en: {
    title: "Alts' personality",
    intro: "When your own characters play as your bots, each one can have its own character: a mood and a few words. "
      + "The words go to the model as a description of the character, never as an order.",
    noAlts: "IncludeAlts is off: your characters answer with the usual lines, without a personality.",
    missing: "The personality table is not in the database yet: it comes with CoA Bots 3.5 (the world creates it when it starts).",
    empty: "No profile yet: an alt gets one when it joins your group (with IncludeAlts and AltPersonality on).",
    character: "Character", mood: "Mood", words: "In a few words", state: "Now",
    moods: { "": "— none —", grumpy: "grumpy", kind: "kind", joker: "joker", shy: "shy", proud: "proud", curious: "curious", stoic: "stoic", cheerful: "cheerful" },
    states: { none: "random, not drawn yet", auto: "random", edited: "yours", off: "none" },
    models: "Ready-made: ",
    save: "Save", auto: "Random", off: "No personality", left: n => n + " left",
    saved: "Saved.", applied: "Saved and applied by the world.", within: "Saved: your characters take it within a minute.",
    level: l => "level " + l,
    templates: {
      grumpy: "Never pleased: grumbles about everything and slips in teasing little remarks.",
      kind: "Very kind: congratulates everyone and cheers the group on.",
      joker: "A joke for every situation, even at the worst moment.",
      shy: "Shy: speaks little and softly, but always to the point.",
      proud: "Proud of every deed and fond of boasting, but loyal to the group.",
      curious: "Asks about everything: every place and every creature is a new mystery.",
      stoic: "Calm whatever happens: short sentences, never a sign of panic.",
      cheerful: "Always in a good mood: finds the bright side of every wipe.",
    },
    lang: "Language", langs: { auto: "auto (yours)", en: "English", fr: "Français", es: "Español (soon)" },
    langHelp: "The language this alt speaks to anyone. Auto: it follows you.", ordered: l => "order given in game: " + l,
    errors: {},
    warn: { bot: "the word “bot” is refused in game: these words would be ignored, the mood alone stays",
            sentence: "a sentence over 110 characters is refused in game: cut it in two" },
  },
  fr: {
    title: "Personnalité des alts",
    intro: "Quand tes propres personnages jouent comme tes bots, chacun peut avoir son caractère : une humeur et quelques mots. "
      + "Ces mots vont au modèle comme une description du personnage, jamais comme un ordre.",
    noAlts: "IncludeAlts est désactivé : tes personnages répondent avec les phrases habituelles, sans personnalité.",
    missing: "La table des personnalités n’est pas encore dans la base : elle vient avec CoA Bots 3.5 (le monde la crée à son démarrage).",
    empty: "Aucun profil pour l’instant : un alt reçoit le sien quand il rejoint ton groupe (IncludeAlts et AltPersonality activés).",
    character: "Personnage", mood: "Humeur", words: "En quelques mots", state: "Maintenant",
    moods: { "": "— aucune —", grumpy: "grognon", kind: "gentil", joker: "blagueur", shy: "timide", proud: "fier", curious: "curieux", stoic: "stoïque", cheerful: "joyeux" },
    states: { none: "au hasard, pas encore tirée", auto: "au hasard", edited: "à toi", off: "aucune" },
    models: "Modèles : ",
    save: "Enregistrer", auto: "Au hasard", off: "Sans personnalité", left: n => n + " restants",
    saved: "Enregistré.", applied: "Enregistré et appliqué par le monde.", within: "Enregistré : tes personnages le prennent en moins d’une minute.",
    level: l => "niveau " + l,
    templates: {
      grumpy: "Jamais content : râle sur tout et glisse de petites remarques taquines.",
      kind: "D’une grande gentillesse : félicite tout le monde et encourage le groupe.",
      joker: "Une blague pour chaque situation, même au pire moment.",
      shy: "Timide : parle peu et à voix basse, mais toujours juste.",
      proud: "Fier de chaque exploit, aime se vanter, mais reste loyal au groupe.",
      curious: "Pose des questions sur tout : chaque lieu, chaque créature l’intrigue.",
      stoic: "Calme en toute circonstance : phrases courtes, jamais de panique.",
      cheerful: "Toujours de bonne humeur : voit le bon côté de chaque échec.",
    },
    lang: "Langue", langs: { auto: "auto (la tienne)", en: "English", fr: "Français", es: "Español (bientôt)" },
    langHelp: "La langue que cet alt parle à tout le monde. Auto : il suit la tienne.", ordered: l => "ordre donné en jeu : " + l,
    errors: { "Unknown language.": "langue inconnue.", "At most 200 characters.": "200 caractères au plus.", "Unknown mood.": "humeur inconnue.",
              "Pick a mood or write a few words.": "choisis une humeur ou écris quelques mots.", "No such character.": "personnage introuvable." },
    warn: { bot: "le mot « bot » est refusé en jeu : ces mots seraient ignorés, l’humeur seule resterait",
            sentence: "une phrase de plus de 110 caractères est refusée en jeu : coupe-la en deux" },
  },
  zh: {
    title: "小号性格",
    intro: "当你自己的角色作为机器人在队伍里时，每个角色都可以有自己的性格：一种脾气加几句话。"
      + "这些话是作为角色描述交给模型的，永远不会当成命令。",
    noAlts: "IncludeAlts 已关闭：你的角色用平时的台词回答，没有性格。",
    missing: "性格表还没进数据库：它随 CoA Bots 3.5 一起来（世界服务器启动时自动建表）。",
    empty: "还没有任何档案：小号加入你的队伍时才会有一份（需要 IncludeAlts 与 AltPersonality 都开着）。",
    character: "角色", mood: "脾气", words: "用几句话说说", state: "当前",
    moods: { "": "— 不设 —", grumpy: "暴躁", kind: "和善", joker: "爱开玩笑", shy: "腼腆", proud: "自负", curious: "好奇", stoic: "沉稳", cheerful: "开朗" },
    states: { none: "随机，还没抽", auto: "随机", edited: "你定的", off: "不设" },
    models: "现成的：",
    save: "保存", auto: "随机", off: "不要性格", left: n => "还剩 " + n + " 字",
    saved: "已保存。", applied: "已保存，世界已应用。", within: "已保存：你的角色会在一分钟内采用。",
    level: l => "等级 " + l,
    templates: {
      grumpy: "从不满意：什么都要嘟囔两句，还爱夹带点调侃。",
      kind: "非常和善：夸每一个人，给队伍打气。",
      joker: "什么场合都能开个玩笑，哪怕是最糟的时候。",
      shy: "腼腆：话少、声音轻，但总说到点子上。",
      proud: "为每件功绩骄傲，爱吹两句，但忠于队伍。",
      curious: "什么都要问：每个地方、每种生物都是新的谜。",
      stoic: "无论发生什么都很镇定：句子短，从不慌张。",
      cheerful: "总是好心情：每次团灭都能找出好的一面。",
    },
    lang: "语言", langs: { auto: "自动（跟你）", en: "English", fr: "Français", es: "Español（待上线）" },
    langHelp: "这个小号对所有人说的语言。自动：跟着你。", ordered: l => "游戏里下过的指令： " + l,
    errors: { "Unknown language.": "未知的语言。", "At most 200 characters.": "最多 200 个字。", "Unknown mood.": "未知的脾气。",
              "Pick a mood or write a few words.": "选一种脾气，或者写几句话。", "No such character.": "找不到这个角色。" },
    warn: { bot: "游戏里不接受“机器人”这个词：这些话会被忽略，只留下脾气",
            sentence: "超过 110 个字的长句游戏里不接受：请拆成两句" },
  },
};
let ALTS = null, ALTS_NOTE = "";

function altsWords() { return ALTS_WORDS[lang] || ALTS_WORDS.en; }
async function loadAlts() {
  ALTS = await getJson("/api/alts").catch(error => ({ error: String(error) }));
  renderAlts();
}
function altRow(w, r, many) {
  const g = esc(r.guid), lim = ALTS.limit;
  const moods = ["", ...ALTS.moods].map(m => '<option value="' + esc(m) + '"' + (m === r.mood ? " selected" : "") + ">" + esc(w.moods[m] || m) + "</option>").join("");
  const templates = ALTS.moods.map(m => '<button class="btn small" type="button" data-alt-template="' + esc(m) + '" data-alt="' + g + '" title="'
    + esc(w.templates[m] || "") + '">' + esc(w.moods[m] || m) + "</button>").join("");
  const warn = typeof filterWarnings === "function" ? warningsText(w.warn, filterWarnings(r.text)) : "";
  // the alt's flag (CoA Bots 3.4.2): only when the server has the language table (ALTS.langs); Español is shown, not offered yet
  const flag = !ALTS.langs ? "" : '<td><span class="bot-lang-pick">' + botFlag(r.lang) + '<select data-alt-lang="' + g + '" data-bot-flag title="' + esc(w.langHelp) + '">'
    + ["auto", ...ALTS.langs, "es"].map(l => '<option value="' + esc(l) + '"' + (l === r.lang ? " selected" : "")
      + (l === "auto" || ALTS.langs.includes(l) ? "" : " disabled") + ">" + esc(w.langs[l] || l) + "</option>").join("") + "</select></span>"
    + ((r.orders || []).length ? '<br><span class="meta">' + esc(w.ordered(r.orders.join(", "))) + "</span>" : "") + "</td>";
  return '<tr data-alt-row="' + g + '"><td><b>' + esc(r.name) + '</b><br><span class="meta">' + esc(w.level(r.level))
    + (many ? " · " + esc(r.account) : "") + '</span></td><td><span class="legend-state alt-state-' + esc(r.state) + '">' + esc(w.states[r.state] || r.state)
    + '</span></td><td><select data-alt-mood="' + g + '">' + moods + "</select></td>" + flag
    + '<td class="alt-text"><textarea data-alt-text="' + g + '" rows="2" maxlength="' + lim + '">' + esc(r.text) + "</textarea>"
    + '<span class="meta"><span data-alt-left="' + g + '">' + esc(w.left(lim - r.text.length)) + "</span></span> "
    + '<span class="warn" data-alt-warn="' + g + '">' + esc(warn) + "</span>"
    + '<div class="mind-row alt-templates"><span class="meta">' + esc(w.models) + "</span>" + templates + "</div></td>"
    + '<td class="legend-actions"><button class="btn small" type="button" data-alt-save="' + g + '">' + esc(w.save) + "</button>"
    + '<button class="btn small" type="button" data-alt-auto="' + g + '">' + esc(w.auto) + "</button>"
    + '<button class="btn small" type="button" data-alt-off="' + g + '">' + esc(w.off) + "</button></td></tr>";
}
function renderAlts() {
  const host = document.getElementById("mindAlts");
  if (!host) return;
  const w = altsWords();
  const head = '<section class="card"><h2>' + esc(w.title) + '</h2><p class="meta">' + esc(w.intro) + "</p>";
  if (!ALTS || ALTS.error) { host.innerHTML = head + '<p class="empty">' + esc((ALTS && serverSays(ALTS.error)) || "…") + "</p></section>"; return; }
  if (ALTS.missing) { host.innerHTML = head + '<p class="warn">' + esc(w.missing) + "</p></section>"; return; }
  const include = typeof mindsSetting === "function" ? mindsSetting("AiPlayerbot.CoaMind.IncludeAlts") : {};
  const many = new Set(ALTS.rows.map(r => r.account)).size > 1;
  host.innerHTML = head + (include.key && include.value !== "1" ? '<p class="warn">' + esc(w.noAlts) + "</p>" : "")
    + (ALTS.rows.length ? '<table class="legends alts"><thead><tr><th>' + esc(w.character) + "</th><th>" + esc(w.state) + "</th><th>" + esc(w.mood)
      + (ALTS.langs ? "</th><th>" + esc(w.lang) : "") + "</th><th>" + esc(w.words) + "</th><th></th></tr></thead><tbody>" + ALTS.rows.map(r => altRow(w, r, many)).join("") + "</tbody></table>"
      : '<p class="empty">' + esc(w.empty) + "</p>")
    + '<p class="meta" id="altNote">' + esc(ALTS_NOTE) + "</p></section>";
}
async function altsChange(action, body) {
  const w = altsWords();
  let result;
  try {
    const answer = await fetch("/api/alts/" + action, { method: "POST", headers: { "Content-Type": "application/json" }, body: JSON.stringify(body) });
    result = await answer.json();
  } catch (error) {
    result = { error: String(error) };
  }
  if (result.errors || result.error) {
    ALTS_NOTE = (result.error && serverSays(result.error)) || Object.values(result.errors).map(v => (lang === "fr" && w.errors[v]) || serverSays(v)).join(" · ");
  } else {
    ALTS = result;
    // the world reads the table again within a minute; with its console, at once
    const reload = typeof MINDS !== "undefined" && MINDS && MINDS.console && MINDS.running ? await mindsPost("reload") : null;
    ALTS_NOTE = reload ? (reload.error ? w.saved + " " + serverSays(reload.error) : w.applied) : w.within;
  }
  renderAlts();
}

document.addEventListener("click", event => {
  if (PAGE !== "minds") return;
  const t = event.target, w = altsWords(), guid = t.dataset.altSave || t.dataset.altAuto || t.dataset.altOff || t.dataset.alt;
  if (!guid) return;
  const field = k => document.querySelector("[data-alt-" + k + '="' + guid + '"]');
  if (t.dataset.altTemplate) {
    field("mood").value = t.dataset.altTemplate;
    field("text").value = w.templates[t.dataset.altTemplate] || "";
    field("text").dispatchEvent(new Event("input", { bubbles: true }));
  } else if (t.dataset.altSave) {
    t.disabled = true;
    altsChange("edit", { guid: Number(guid), mood: field("mood").value, text: field("text").value });
  } else if (t.dataset.altAuto || t.dataset.altOff) {
    t.disabled = true;
    altsChange(t.dataset.altAuto ? "auto" : "off", { guid: Number(guid) });
  }
});
document.addEventListener("change", event => {
  const guid = event.target.dataset && event.target.dataset.altLang;
  if (!guid || PAGE !== "minds") return;
  event.target.disabled = true;
  altsChange("lang", { guid: Number(guid), lang: event.target.value });
});
document.addEventListener("input", event => {
  const guid = event.target.dataset && event.target.dataset.altText;
  if (!guid || !ALTS) return;
  const left = document.querySelector('[data-alt-left="' + guid + '"]'), warn = document.querySelector('[data-alt-warn="' + guid + '"]');
  if (left) left.textContent = altsWords().left(ALTS.limit - event.target.value.length);
  if (warn && typeof filterWarnings === "function") warn.textContent = warningsText(altsWords().warn, filterWarnings(event.target.value));
});
