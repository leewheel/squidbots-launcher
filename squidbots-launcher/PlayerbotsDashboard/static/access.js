/* The shared page (dashboard.json "access"): what everyone sees, and a sign-in for game masters. This file only shows or
 * hides things: the server checks every request again (webapp/access.py). The password stays in this page: it proves it
 * knows it (SRP with the game's own salt), and never sends it. */
const ACCESS_WORDS = {
  en: { signIn: "GM sign-in", signOut: "Sign out", title: "GM sign-in", help: "Use your account of the game. Your password is not sent: this page only proves that you know it.",
    account: "Account", password: "Password", go: "Sign in", close: "Close", checking: "Checking…", level: n => "GM level " + n,
    away: "Sign-in only works from the local network or a VPN.", needed: "Sign in with a game master account to open this page.", failed: "The dashboard did not answer.",
    staff: "Staff", staffHelp: "Moderators, game masters and admins: sign in with your game account.", signedIn: "Signed in",
    roles: { 1: "Moderator", 2: "Game master", 3: "Administrator" },
    soonTitle: "Coming later", soon: ["The bots' settings from another machine", "Server logs, crash reports and database backups"] },
  fr: { signIn: "Connexion GM", signOut: "Se déconnecter", title: "Connexion GM", help: "Utilise ton compte du jeu. Ton mot de passe n’est pas envoyé : cette page prouve seulement que tu le connais.",
    account: "Compte", password: "Mot de passe", go: "Se connecter", close: "Fermer", checking: "Vérification…", level: n => "GM niveau " + n,
    away: "La connexion marche seulement depuis le réseau local ou un VPN.", needed: "Connecte-toi avec un compte de maître de jeu pour ouvrir cette page.", failed: "Le dashboard n’a pas répondu.",
    staff: "Équipe", staffHelp: "Modérateurs, MJ et admins : connecte-toi avec ton compte du jeu.", signedIn: "Connecté",
    roles: { 1: "Modérateur", 2: "Maître de jeu", 3: "Administrateur" },
    soonTitle: "À venir", soon: ["Réglages des bots depuis une autre machine", "Journaux du serveur, rapports de plantage et sauvegardes des bases"] },
  //By leewheel 20261206 上游合并后新增的共享页/登录页，原本只有 en/fr，补中文，避免 GM 登录界面回退英文
  zh: { signIn: "GM 登录", signOut: "退出登录", title: "GM 登录", help: "用你的游戏账号登录。密码不会被发送：本页只证明你知道密码。",
    account: "账号", password: "密码", go: "登录", close: "关闭", checking: "验证中……", level: n => "GM 等级 " + n,
    away: "只有从局域网或 VPN 才能登录。", needed: "请用游戏管理员账号登录后打开本页。", failed: "仪表盘没有响应。",
    staff: "工作人员", staffHelp: "协管、游戏管理员与管理员：请用你的游戏账号登录。", signedIn: "已登录",
    roles: { 1: "协管", 2: "游戏管理员", 3: "管理员" },
    soonTitle: "后续功能", soon: ["从其他机器更改机器人设置", "服务器日志、崩溃报告与数据库备份"] },
  //End By leewheel
};
const XW = () => ACCESS_WORDS[lang] || ACCESS_WORDS.en;
let ME = { level: 0, may: [], home: true }, TIPS_ASKED = false;
document.body.classList.add("shared");       // the auction house bot's buttons stay on the server's own page

// The realm shown, on every question to the server (the private page does the same).
{
  const ask = window.fetch.bind(window);
  window.fetch = (url, options) => ask(typeof url === "string" && url.startsWith("/api/") && !/[?&]realm=/.test(url)
    ? url + (url.includes("?") ? "&" : "?") + "realm=" + REALM : url, options);
}
async function accessPost(path, body) {
  try {
    const answer = await fetch("/api/" + path, { method: "POST", headers: { "Content-Type": "application/json" }, body: JSON.stringify(body || {}) });
    return await answer.json();
  } catch (error) { return { error: XW().failed }; }
}

/* ---------------- the proof (its arithmetic is in server.js) ---------------- */
function srpProof(name, password, salt, B) {
  const x = srpX(name, password, salt), a = BigInt("0x" + hexOf(crypto.getRandomValues(new Uint8Array(32))));
  const A = hex64(powMod(7n, a)), u = BigInt("0x" + sha1Hex(A + B));
  const base = ((BigInt("0x" + B) - 3n * powMod(7n, x)) % SRP_N + SRP_N) % SRP_N;
  return { A: A, proof: sha1Hex(name + ":" + A + ":" + B + ":" + hex64(powMod(base, a + u * x))) };
}

/* ---------------- signing in and out ---------------- */
const accessBox = document.createElement("div");
accessBox.className = "access-box";
document.getElementById("langButton").before(accessBox);
// On a computer, the sign-in sits at the bottom of the menu, with who is signed in and Sign out (the user, 05/12: in the
// top bar it was hard to see that one can sign in). A phone keeps it in the top bar.
const accessSide = document.createElement("div");
accessSide.className = "access-side";
document.querySelector("nav.side").append(accessSide);
const accessDialog = document.createElement("dialog");
accessDialog.className = "access-dialog";
document.body.append(accessDialog);

function renderAccess() {
  const words = XW();
  accessBox.innerHTML = ME.level ? '<span class="pill"><b>' + esc(ME.name) + '</b> <span class="meta">' + esc(words.level(ME.level)) + '</span></span><button class="btn small" type="button" data-access="out">' + esc(words.signOut) + "</button>"
    : '<button class="btn small gold" type="button" data-access="in">' + esc(words.signIn) + "</button>";
  accessSide.innerHTML = ME.level
    ? '<p class="access-who"><i class="dot on" aria-hidden="true"></i><span><b>' + esc(ME.name) + '</b><span class="meta">' +
      esc(words.signedIn + " · " + (words.roles[ME.level] || words.level(ME.level))) + '</span></span></p><button class="btn small" type="button" data-access="out">' + esc(words.signOut) + "</button>"
    : '<p class="nav-title">' + esc(words.staff) + '</p><p class="meta">' + esc(words.staffHelp) + '</p><button class="btn gold" type="button" data-access="in">' + esc(words.signIn) + "</button>";
  for (const group of document.querySelectorAll(".nav-group[data-level]")) group.hidden = ME.level < Number(group.dataset.level);
}
function openSignIn() {
  const words = XW();
  accessDialog.innerHTML = '<form method="dialog"><h2>' + esc(words.title) + "</h2><p>" + esc(ME.home ? words.help : words.away) + "</p>" + (ME.home ?
    '<label>' + esc(words.account) + '<input name="account" autocomplete="username" maxlength="32" required></label><label>' + esc(words.password) +
    '<input name="password" type="password" autocomplete="current-password" maxlength="128" required></label>' : "") +
    '<p class="access-error" role="alert"></p><div class="gm-buttons">' + (ME.home ? '<button class="btn" type="submit">' + esc(words.go) + "</button>" : "") +
    '<button class="btn small" type="button" data-access="close">' + esc(words.close) + "</button></div></form>";
  accessDialog.showModal();
}
accessDialog.addEventListener("submit", async event => {
  event.preventDefault();
  const form = event.target, out = form.querySelector(".access-error"), button = form.querySelector("[type=submit]");
  const name = gameUpper(form.elements.account.value.trim()), password = form.elements.password.value;
  if (button.disabled) return;
  button.disabled = true;
  out.textContent = XW().checking;
  let answer = await accessPost("login/start", { account: name });
  if (!answer.error) {
    const proof = srpProof(name, password, answer.salt, answer.B);
    answer = await accessPost("login", { id: answer.id, A: proof.A, proof: proof.proof });
  }
  form.elements.password.value = "";
  button.disabled = false;
  if (answer.error) { out.textContent = serverSays(answer.error); return; }
  accessDialog.close();
  await loadMe();
});
document.addEventListener("click", async event => {
  const button = event.target.closest("[data-access]");
  if (!button) return;
  if (button.dataset.access === "in") openSignIn();
  if (button.dataset.access === "close") accessDialog.close();
  if (button.dataset.access === "out") { await accessPost("logout"); await loadMe(); }
});
// Minds' script, once an administrator of the realm shown is signed in: asked once for a realm. Refused (401, 403),
// not again; any other failure (a busy or restarted dashboard, the network): at the next reading of the account, a minute later.
let MINDS_ASKED = "";
function askMindsScript() {
  if (MINDS_ASKED === REALM || typeof showMindsPage === "function") return;
  MINDS_ASKED = REALM;
  const script = document.createElement("script"), realm = REALM;
  script.src = "static/minds.js?realm=" + REALM;
  script.onload = showShared;
  script.onerror = async () => {               // the event does not say why: ask for the status
    script.remove();
    const status = await fetch(script.src, { cache: "no-store" }).then(answer => answer.status).catch(() => 0);
    if (status !== 401 && status !== 403 && MINDS_ASKED === realm) MINDS_ASKED = "";
  };
  document.head.append(script);
}
// What to set on the server, in the cards of Living world: for an administrator, never in what a visitor receives.
async function loadTips() {
  if (ME.level < 3) {                          // signed out, or no longer an administrator: a fresh page keeps nothing of it
    if (TIPS || MINDS_ASKED) { TIPS = null; location.reload(); }
    return;
  }
  askMindsScript();
  if (TIPS || TIPS_ASKED) return;
  TIPS_ASKED = true;
  const tips = await fetch("/api/tips", { cache: "no-store" }).then(answer => (answer.ok ? answer.json() : null)).catch(() => null);
  TIPS_ASKED = false;
  if (!tips || ME.level < 3) return;                 // signed out meanwhile
  TIPS = tips;
  learnSays(tips.says);
  renderVivant();
}
async function loadMe() {
  const before = ME.level + ME.may.join();
  try { ME = await (await fetch("/api/me", { cache: "no-store" })).json(); } catch (error) { return; }
  renderAccess();
  loadTips();
  if (before !== ME.level + ME.may.join()) showShared();
}

/* ---------------- the pages the shared page adds ---------------- */
const GM_PAGES = { server: "serverPage", gm: "gmPage" };
function showShared() {
  if (typeof ALSO === "object" && ALSO[VIEW]) showPage();      // Server control's parts follow the level just read
  showServerPage("");
  showVivantPage("");
  if (!ME.level) {                             // signed out: nothing a game master saw stays in the page
    PERF = GMDATA = null;
    for (const page in GM_PAGES) document.getElementById(GM_PAGES[page]).innerHTML = page === PAGE ? '<div class="banner">' + esc(XW().needed) + "</div>" : "";
  }
  // Minds: administrators only (the server asks level 3 again); below, nothing of it stays in the page.
  const minds = typeof showMindsPage === "function";       // its script comes once an administrator is signed in
  if (ME.level >= 3) { if (minds) showMindsPage(PAGE); }
  else {
    if (minds) { showMindsPage(""); MINDS = null; }
    document.getElementById("mindsPage").innerHTML = PAGE === "minds" ? '<div class="banner">' + esc(XW().needed) + "</div>" : "";
  }
  if (PAGE === "armory") renderArmory();
  if (PAGE === "vivant" || (VIEW === "control" && ME.level >= 3)) showVivantPage(PAGE);
  if (VIEW === "economy") showServerPage("market");          // the auction house, under the bots' economy
  else if (ME.level && PAGE in GM_PAGES) showServerPage(PAGE);
}
// Only the actions this account may do, and what is not there yet, said as such.
function trimGm() {
  const host = document.getElementById("gmPage"), words = XW();
  for (const button of host.querySelectorAll("[data-gm]")) if (!ME.may.includes(button.dataset.gm)) button.remove();
  for (const row of host.querySelectorAll(".gm-row")) if (!row.querySelector("[data-gm]")) row.remove();
  if (!ME.may.includes("restart")) for (const card of host.querySelectorAll(".gm-world")) card.remove();
  if (!ME.may.includes("newaccount")) for (const card of host.querySelectorAll(".gm-account")) card.remove();
  if (host.querySelector(".gm-console")) host.insertAdjacentHTML("beforeend", '<section class="card" data-view="gm"><h2>' + esc(words.soonTitle) + "</h2><ul>" + words.soon.map(s => "<li>" + esc(s) + "</li>").join("") + "</ul></section>");
}

document.addEventListener("DOMContentLoaded", () => {
  const draw = renderGm;
  renderGm = () => { if (!ME.level) return; draw(); trimGm(); gmShowView(); };
  window.addEventListener("hashchange", showShared);
  document.getElementById("langButton").addEventListener("click", () => { renderAccess(); showShared(); });
  renderAccess();
  showShared();
  loadMe();
  setInterval(() => { if (!document.hidden) loadMe(); }, 60000);
});
