/* View as (this machine's page only): the menu a visitor of the public site, a visitor of the shared page, a moderator,
 * a game master and an administrator see. Only a preview of the menu: the server checks the same levels on every
 * request of the shared page (webapp/access.py), and this page keeps every right. */
{
  const WORDS = {
    en: { label: "View as", hint: "Preview of the menu each one sees; this page keeps every right.",
      options: [["-1", "Public site"], ["0", "Shared page, signed out"], ["1", "Moderator (1)"], ["2", "Game master (2)"], ["3", "Administrator (3)"]] },
    fr: { label: "Voir comme", hint: "Aperçu du menu que chacun voit ; cette page garde tous les droits.",
      options: [["-1", "Site public"], ["0", "Page partagée, déconnecté"], ["1", "Modérateur (1)"], ["2", "Maître de jeu (2)"], ["3", "Administrateur (3)"]] },
    //By leewheel 20261206 上游合并后新增的「以谁的身份查看」下拉，原本只有 en/fr，补中文
    zh: { label: "以谁的身份查看", hint: "预览各自身份能看到的菜单；本页始终保留全部权限。",
      options: [["-1", "公开站点"], ["0", "共享页，未登录"], ["1", "协管（1）"], ["2", "游戏管理员（2）"], ["3", "管理员（3）"]] },
    //End By leewheel
  };
  const pick = document.createElement("select");
  pick.className = "view-as";
  document.getElementById("langButton").before(pick);
  let seen = "3";
  try { seen = sessionStorage.getItem("squidbots-view-as") || "3"; } catch (error) { /* ignore */ }
  const fill = () => {
    const words = WORDS[lang] || WORDS.en;
    pick.title = words.hint;
    pick.setAttribute("aria-label", words.label);
    pick.innerHTML = words.options.map(([value, text]) => '<option value="' + value + '">' + esc(words.label + ": " + text) + "</option>").join("");
    pick.value = seen;
  };
  const apply = () => {
    const level = Number(seen);
    for (const group of document.querySelectorAll(".nav-group[data-level]")) group.hidden = level < Number(group.dataset.level);
    // The armory and the auction house are on the shared page, not on the public site.
    for (const link of document.querySelectorAll('.nav-link[href="#armory"], .nav-link[href="#market"]')) link.hidden = level < 0;
    document.body.classList.toggle("viewing-as", level < 3);
    const here = document.querySelector('.nav-link[href="#' + location.hash.slice(1).split("/")[0] + '"]');
    // Settings' link stays hidden until the realms list answered: dashboard.js alone sends that page away.
    if (here && ((here.hidden && here.getAttribute("href") !== "#settings") || here.closest(".nav-group[hidden]"))) location.hash = "#world";
  };
  pick.addEventListener("change", () => {
    seen = pick.value;
    try { sessionStorage.setItem("squidbots-view-as", seen); } catch (error) { /* ignore */ }
    apply();
  });
  document.getElementById("langButton").addEventListener("click", fill);
  fill();
  apply();
}
