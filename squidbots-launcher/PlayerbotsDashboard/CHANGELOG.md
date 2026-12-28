# Changelog

## 3.7.0 (2026-12-28, for CoA Bots 3.7.0)

- **等级分布逐日曲线**：鲜活页新增 1-19 / 20-39 / 40-59 / 60 级机器人数量与占比曲线（90 天逐日、含一周变化与低等级稀少提醒）；全站等级段统一为 1-9、10-19…50-59 与 60 级。
- **竞技场机器人数据**：鲜活、组队与 PvP 页显示当前竞技场机器人数与占在线比例（服务端配置允许时附目标占比）；“新血”页说明受保护不会被替换的角色数。
- **新词更清晰、细节更顺**：等级分位数改为直白说法；重载机器人设置页不再跳回首页；世界地图、机器人卡片与名单文案补齐语言适配。
- **GM 与公共页安全加固**：未满管理员等级的 GM 不再看到封禁日志或封禁回执里的账号名；同一地址连续输错密码按地址限流；已完成清扫队伍公开页不再露出真实玩家名字。
- **数据曲线更稳更省内存**：每 10 分钟自动记点（不开页面也照记），大样本战场统计不再把内存塞满；数据库短暂不应答时保留上次数据并提示读取时间；战利品与聊天记录不漏首行。
- 保留全部简体中文词条、中文默认语言、断线容错展示与启动器面板打开功能。

## 3.6.1 (2026-12-24, for CoA Bots 3.6.1)

- **PvP 页**：新增「阿肯城废墟」「风暴之眼」两行，冬季战场场次并入对应战场行单独标注。
- **装备库**：物品来源细分为「来源未知 / 未追踪 / 荣誉商人」，PvP 商人出售的装备带悬停说明；团队模拟掉落的来源中文标为「团队副本掉落」。
- **鲜活页**：新增「本周晚间团队副本」卡片与「今日 60 级机器人模拟次数」。
- 保留全部简体中文词条与启动器面板打开功能。

## 3.4.9 (2026-12-12, for CoA Bots 3.5.0)

- **Linux**: Server control finds the worldserver and reads its memory, processor use and listening ports from /proc on a Linux server (built by hand or run in Docker), as it does on Windows. The /proc reading follows the Linux support [worldofd2](https://github.com/worldofd2) and [N3rdmade](https://github.com/N3rdmade) wrote for this dashboard.
- **World console account from the environment**: a server without the repack's Settings/repack.json gives the RA account with `COA_RA_USERNAME` and `COA_RA_PASSWORD` (and `COA_RA_PORT`). The password is only sent to the console at 127.0.0.1, never written, shown or logged.
- **Mail of several items**: on the game master page, Find looks up the world's items by name (or number), Add puts them in the mail (12 at most, as the game allows, each with its count) and Send by mail sends them in one mail. An item number alone still sends that one item.
- **Teleport a player** to a place the console's `.tele` knows (the world's game_tele, offered as you type), from the player's line, after a confirmation. Game masters (level 2) by default, like Unstuck.

## 3.4.5 (2026-12-10, for CoA Bots 3.4.7)

- **Journals on a server without the launcher**: the Loot card and the PvP page offer **Turn the journals on** on the server PC's page, with no Settings page needed, and it writes the bots' loot and CoA journals too (BotLoot, CoaBots), which nothing else writes on a server built by hand (Docker, say). Before, only the players' chat could be turned on there, and the Loot card pointed to a button that was not shown. The running worlds read the lines again at once. A line the running worldserver.conf already has (CoA Bots writes the bots' loggers at every start) is not added to its template.

## 3.4.4 (for CoA Bots 3.4.4)

- **Players' chat from Live chat**: Live chat says when the players' chat is not recorded (it then shows the bots only). On the server PC's dashboard, "Record the players' chat" turns it on, with no Settings page needed (a launcher's server has none): only the chat lines (ChatLog.Enable and the chat loggers) are written, in the file the server starts from and in the one it runs with, after a backup, then the running worlds read them again at once. The shared page only says it.
- **Chat.log keeps 7 days**: the dashboard cuts the lines older than 7 days once an hour, since the players' whispers are in it (`"chatKeepDays"` in dashboard.json; 0 keeps everything).
- **Game masters ban and unban**: level 2 by default, from the player's line (the account comes from the character); `"bans": 3` in `"access"` keeps it for administrators. A ban still never reaches an account of the GM's own level or higher.
- **Server version**: Server control shows the server's version (CoA Bots, its core revision and build date, else the repack's release), read from the server's files, so it shows with the world stopped too.
- **Close a report**: each report from the game has a Close button (moderators and up), and Reopen once closed; the closed ones are folded under the others and no longer count as new. Only the dashboard marks them: the game's tables, the bug-report spool and its relay keep them as they are. Each close is written to the GM journal.

## 3.4.3 (for CoA Bots 3.4.3)

- **Shared page (optional, off by default)**: a second page for the other PCs of your network, turned on only when you give it a port ("access": {"port": ...} in dashboard.json). Visitors see the public pages; staff sign in with their game account from the bottom of the menu, which then shows who is signed in, their role and Sign out (the password never leaves the browser: the game's own SRP proof). Moderators (GM level 1) get the tickets, the reports and who is online; game masters (level 2) the GM page and its accounts; administrators (level 3) the server control and Minds.
- **GM page**: the tickets of the game's help window (a red count on the Tickets link shows those no one answered yet; on Reports, those that came since you last looked), the bug-report window's reports (read only), announcements, restart and stop with a countdown that warns the players, and planned restarts (days, hour, warning). A stopped world, or a console that does not answer yet, greys the actions and says why. Each action is written to a journal with who did it.
- **Server control on one page**: the restart and stop, the server's health and the bots' health and journal, without the tabs that hid them and without the figures and curves shown twice (Health and Bots health had too much in common). Old Health and Bots health links open it.
- **Logs (administrators)**: at the bottom of Server control, the end of one of the server's journals (Server.log, Errors.log, CoaBots.log and the others the server writes; never Chat.log, Auth.log or bot-accounts.log), newest line at the bottom, a filter, errors and warnings only, read again every 15 s. Passwords, connection strings, keys, addresses and e-mails are masked before a line leaves the server.
- **Live chat (moderators and up)**: what is said in the game, read again every 5 s, with a "players only" box that hides the bots. Staff can read whispers to act on abuse; requires chat logging to be turned on. Moderators and up by default, never visitors nor level 0 accounts; `"whispers"` in `"access"` raises the level to 2 or 3, or 4 for nobody. It replaces the old Chat page, which is gone: its bots' language and journal cards are in Settings.
- **Players' chat in the journal**: "Turn the journals on" now also sets `ChatLog.Enable = 1` and the `chat.*` loggers, so Live chat shows what the players say, not only the bots. Live chat says so when no player line is there.
- **Living world journal**: the newest 10 lines instead of 200; the filters still count the 200.
- **Accounts**: game masters create player accounts with their level; an administrator may create another administrator. The password is turned into the game's salt and verifier in the browser.
- **Menu by audience**: Public, Moderator, Game master and Admin groups. Bots, Living world, Economy (the bots' economy with the auction house under it), Loot (the latest finds, with the bots' simulated dungeons in its Dungeons tab, marked "simulated") and Groups & dungeons each have their own entry; Equipment sits under Everyone online; "What they do" and the capitals open Living world; Most talkative moved there too (Where they are left it: Overview shows the zones), Economy's Crafts, 24 h keeps 10 rows like the best sellers, the Guilds card shows the 15 with the most members, and the Chat page stays on this PC's dashboard only (the live feed). Old links still open the right page.
- **View as**: on this PC's dashboard, preview the menu each level sees.
- **Armory front page**: top item level and top achievement points (all, players, bots) in ranked cards, and the last 5 achievements on a character's sheet. Visitors see achievements; gold stays hidden.
- **Loading**: a page still waiting for its data (PvP, Living world, the armory's tops, the GM pages) says "Loading…" with a small wheel instead of staying blank; Living world, Economy and Groups & dungeons switch at once.
- **Phone view**: the menu becomes a bar that scrolls sideways, and no table or card widens the page.
- **Fixes**: the shared page was not built from the installed files (their line endings); Minds was empty on the shared page; a visitor's armory sheet did not open; a second dashboard on a port already taken stops with a clear message; watch-and-restart.ps1 no longer starts a world that was stopped on purpose (it blocked updates), and takes -LogDir and -CrashDir for the repack's layout.

## 3.4.2 (for CoA Bots 3.4.2)

- **Bots' language (Minds page and Chat page)**: English, Français or Español, each with a small flag drawn in the page (the United States flag for English), the launcher's 3 choices. Bots speak it everywhere, their usual lines and IA MIND+; a player who writes to them in another language is answered in theirs. A realm still at -1 (the old "game client" value) shows English and is left as it is until you pick one; "Apply now" also sends .reload config.
- **A language flag for each alt**: next to its mood, Auto (it follows you), English or Français (Español shown, coming later). An order given in game ("speak english") is shown under it, read only. Hidden on a server before CoA Bots 3.4.2.
- **Minds page in French**: the settings' help texts are now in French too.
- **Chatter, livelier by default**: your alts chat in party every 2 to 4 minutes (was 5 to 10). New on a 3.4.2 server: bots chat in a raid (RaidChatter), your alts too (AltChatterRaid), every 1 to 3 minutes by default (RaidChatterMinMinutes, RaidChatterMaxMinutes). A server before 3.4.2 does not show these.
- **Living world, gear60**: a simulated dungeon shows its tier next to its name (heroic or mythic; normal shows nothing), and the battlegrounds card has a new line, "Honor gear bought today", after a simulated battleground and in the honor rounds of real battlegrounds. A server without these figures shows the page as before.

## 3.4.1 (for CoA Bots 3.4.1)

- **IA Legends (new, from the Minds page)**: the legends the CoA Mind bots know and praise when a player names one. See the list (name, aliases, story, and whether each is shipped, edited, deleted or yours), add, edit, delete, and restore the shipped text. An update only adds the new legends: what you edit or delete stays as you left it, and a deleted legend stays listed, marked deleted. Names are kept to 24 characters, stories to 300, on one line; the bots read the list again within a minute.
- **IA Legends, warnings**: a story with the word "bot" or a sentence over 110 characters is flagged while you type and in the list: the reply filter refuses them in game.
- **Alts' personality (new, on the Minds page)**: when one of your own alts joins your group, the server gives it a profile with a mood of its own. The page lists these profiles: pick one of 8 moods (grumpy, kind, joker, shy, proud, curious, stoic, cheerful), write a few words of role play (200 characters, one line) or click a ready-made one, save, set it back to random, or turn it off. Your alts take it within a minute, or at once through the console.
- **Minds, new settings**: My guild's bots answer me in /g (Guild), My alts talk with IA MIND+ (IncludeAlts), My alts have a personality (AltPersonality), how many bots answer a line to the whole raid (RaidRepliesMax 1 to 3, RaidRepliesMin never above it), and My alts chat in party now and then (AltChatter, every 5 to 10 minutes by default: AltChatterMinMinutes 1 to 60, AltChatterMaxMinutes up to 120, never below Min).

## 3.4.0 (for CoA Bots 3.4)

- **Loot, what became of each epic and rare**: with CoA Economy 3.4, each find the module follows (the bots' epics
  and rares bound when equipped) carries a badge: in the bag, worn, at the auction house (price), sold (price, to a player, a bot or the AH
  bot), auction expired, sold to a vendor (price), disenchanted, destroyed, unworn (taken off after being worn), or unknown when the item left the paths that
  are followed. The dashboard keeps each item's trail itself, so a sale days after the loot still shows.
  A summary under the card counts the items followed by what became of them, rares and epics side by side, with the
  gold received (sold, sold to a vendor) or asked (auction house, expired); the quality select hides the rares.
- **General loot**: collection items (quality 6 on CoA, such as companions) and heirlooms are no longer shown as
  better than epic; they are left out of the card like the event items.
- **Minds** (private page): connects the dashboard to CoA Mind, the bots that answer players with a language model
  you run yourself in Ollama. The page tests the Ollama address (http only) and lists its models, writes the
  AiPlayerbot.CoaMind.* settings within their bounds (CoA Mind stays off until you turn it on), shows the module's state,
  and lists what each bot remembers of a player for 30 days, with an Erase button (.coamind forget, through the console).
  The dashboard never installs Ollama or a model, and the page is never in the public copy.
- **Accents in the database**: the dashboard now asks MySQL for UTF-8. A bot's memory in French or a character's
  name with an accent no longer breaks a page (Minds showed "No memory table yet", the armory could fail the same way).
- **Minds, memory**: "No memory table yet" only when the table is really missing; any other error is shown. The
  player filter takes the first word, so a name shown with a nickname ("Aldo Rex") finds the character.
- **Minds, without F5**: the memory card is read again every 15 s with the state and the conversations (it waits
  while you type in its filter and keeps its page), and a Refresh button reads all three at once.

## 3.3.1 (for CoA Bots 3.3.1)

- **Armory, gold**: each sheet shows the character's gold, as of its last save, and a small curve of it with one value
  a day, kept 90 days. The curve fills in from the dashboard's first survey of the day.
- **Armory, latest changes**: the last 10 changes to a character's gear, newest first: a piece put on and where it came
  from, an enchantment applied, or a bot's automatic regear (« 23/11 11:00 enchant Crusader on [Item] »). With
  CoA Bots 3.3 only, the block shows when each piece still owned was first put on; an older server shows no block.
- **Armory**: a piece the character made itself reads « Self-craft » there too.
- **General loot**: 100 finds per tab instead of 40, and an "Epic and better" choice. The dashboard keeps its finds
  across restarts and keeps epics apart, so an epic from days ago is still there behind hundreds of newer rare finds.
- **Armory, where each piece came from**: "Dungeon loot" for a dungeon, real or simulated, "Raid loot", and with CoA Bots
  3.3.1 also received by mail, traded, taken from the guild bank, an invasion reward or a gift from another
  character of the same player ("Gift from <name>"). "Looted" now means the open world. A piece with no origin was
  acquired before CoA Bots tracked it, and now says "Acquired before tracking" instead of "Origin unknown".
- **Coins**: below one gold, a sum with no copper reads "30 s" instead of "30 s 0 c"; the enchanters' gold shows
  "1 g 20 s" below 100 gold instead of a rounded "1 g".
- **Realm name**: a dashboard with a single realm now names it in its header and in the browser tab ("Malfurion –
  SquidBots"), read from the realm list of the auth database when dashboard.json gives no name.
- **Updates show at once**: the page asks its scripts and style sheet with a version mark, so a browser shows the new
  dashboard after an update without a forced reload.
- **General loot, gear only**: a find with no item level (an event or quest object such as The "Kodo Egg", which the
  realm's data marks quality 6) no longer shows under "Epic and better".
- **A dashboard bound to its realm**: with "realmId" or "realmName" in dashboard.json, the dashboard lists and serves
  that realm only, whatever ?realm= or the realm picked last asks (two showcase dashboards on one server showed the
  same realm). A player's dashboard, with the launcher's realms, is unchanged. Its server state (running, memory, uptime) comes
  from the realm it shows: "worldPort"/"raPort" in dashboard.json, else the worldserver.conf of its Royaumes folder
  (named by "realmKey" or by the folder of its logs, realm.json or not), else the launcher realm with its id. Before,
  it read the repack's CoA realm and said "server stopped".
- **Server state without the launcher's record**: a world started by hand or by a script is found by its world port,
  so its memory and CPU show.
- **Armory sheet**: the character's gold sits at the top, beside the stats; "Latest changes" moves up beside the
  professions; the Gold card below keeps the 90-day curve. Achievements show for a player's character only, at the
  bottom: the core keeps none for bots.
- **Living world, Enchanters** (new tab): the realm's top 10 enchanters, Horde and Alliance apart, with their skill, the
  orders they served, the gold those orders paid them and how many formulas they know that no trainer teaches; then
  the 20 latest formulas learned that no trainer teaches, and how (from bags, need roll, daily draw, auction house,
  vendor), every quality or blue and better only. Each name opens its armory sheet. Orders and formulas come with CoA Bots 3.3.1; before, the tab says so.
- **Armory, enchanters**: an enchanter's sheet lists the formulas it knows that no trainer teaches and the last orders it
  served; a piece enchanted on order reads "Enchanted by <name>".

## 3.3.0 (for CoA Bots 3.3)

- **Living world, Gear tab**: every hour the dashboard surveys what the bots wear, by band of 10 levels: average item
  level, empty slots, pieces they made themselves or got from another crafter, and the share of enchanted pieces.
- **Day-by-day curves**, kept 90 days: item level, empty slots and enchanted share by band, the bots' gold, and how
  high the bots have levelled (10th, 50th and 90th percentiles). The survey also runs when nobody has the page open,
  as long as the realm is up, so a night without a visitor leaves no hole in the curves.
- **Leveling**: the highest level a bot has reached and when it first got there, and a level curve that goes back
  further than the last 72 hours.
- **General loot**: a new tab with the bots' latest blue and epic finds in dungeons and raids, read from the loot
  journal; with the journal off, the tab says where to turn it on.
- **Activities**: what the bots do is grouped into 6 families; the 14 detailed activities stay one click away.
- **Armory**: enchanted pieces carry a mark on their slot and the enchantment's name in the tooltip, and each sheet
  says how many of its pieces are enchanted.
- **Armory, where each piece came from**: looted, quest reward, bought from a vendor or at the Auction House (AH),
  simulated dungeon loot or starting gear, instead of "Origin unknown". CoA Bots 3.3 notes it when a green or
  better piece is put on, so pieces worn before the update stay unknown until they are replaced.
- **Groups & dungeons, by level band**: finished dungeon runs, real and simulated, counted by the group's average level.
- **Bots page**: an item level column; name, level, item level and zone sort from their column heads, and a second
  click reverses the order.
- A card that depends on an option that is off by default says so and names it instead of staying blank: auction-house
  buys (`AiPlayerbot.CoaEconomy.BotAuctions.BuyLog`), battlegrounds per day (`Battleground.StoreStatistics.Enable`),
  the cost by strategy (`AiPlayerbot.PerfMonEnabled`). Simulated battlegrounds, off by default, show as off.

## 3.1.0 (for CoA Bots 3.1)

- **Economy**: an empty sales, crafts or orders list says "nothing yet in the last 24 h" when CoA Bots says the
  feature is on, and which option turns it on only when it is off (`features` in economy.json). A 3.0 economy.json,
  which has no `features`, reads as before.

## 3.0.0 (for CoA Bots 3.0)

- **Living world**, a new page fed by the files CoA Bots 3.0 writes in `<LogsDir>/squidbot/` while the page is open
  (nothing is written when nobody looks):
  - **Population**: everyone online (players, their alts and bots, random bots), where they are (arena, battleground,
    raid, dungeon, capital, world), by faction and zone, what they do, souls and surnames, and the **XP catch-up**
    (players' front, random bots by level, hourly percentiles).
  - **World life**: invasions, rushes, the capital raid, guilds and guild orders, server firsts, stuck bots over 24 h.
  - **Economy**: auction house, crafting, gathering, smelting, disenchanting, prospecting, the auction clock and the
    auction house bot over 24 h.
  - **Groups & dungeons**: real bot groups, simulated dungeons and battlegrounds, the last in-game dungeon runs.
  - **Health**: the bots' tick outside the ramp-up, and CoaBots.log live with a filter.
  - **Journal**: the world's events.
  - A file a realm does not write says which option turns it on; no made-up figures (`"vivantDemo": true` shows
    them on a test realm only). Curves over 6 h are kept on disk.
- **Server page**: tick and players from CoA Bots when the world console is off; a stop and start between two
  rounds (a new worldserver put in place) is recorded as a restart.
- **World page**: the hours of this run of the server (the total underneath), and the bots online at the level cap.
- **Realms**: a realm of a mode the dashboard does not list yet (Squid World, the launcher's own levelling and living-world realm) is shown from its own
  `realm.json` and configs; with the CoA realm stopped and a single other realm running, the page opens that one.
- `dashboard.json`: paths written with forward slashes work.
- An existing `dashboard.json` needs no change: the new keys (`squidbotDir`, `vivantDemo`) have working defaults.

## 2.9.3 (for CoA Bots 2.9.3)

- Version aligned with CoA Bots 2.9.3 for the CoA Server Manager; no functional change.

## 2.9.2 (for CoA Bots 2.9.2)

- Version aligned with CoA Bots 2.9.2 for the CoA Server Manager; no functional change.

## 2.8.2 (for CoA Bots 2.8.2)

- **Armory from the Bots page**: an Armory button on each bot's row opens its sheet (gear, item tooltips) in a
  window over the list; "Full page" opens the usual Armory page. Escape, the close button, a click outside or a page
  change closes it.
- **Dawnrise (Free Pick)**, the launcher's fourth realm (experimental): found like the others (`Royaumes\dawnrise`,
  realm id 4, bots `RNDFP…`), with its own colour in the realm picker.

## 2.8 (for CoA Bots 2.8)

- **Every realm of the server.** Beside the CoA realm, the Wildcard (Darkmoon) and Warcraft Reborn (Bronzebeard)
  realms the launcher adds are found on their own (`Royaumes\<key>`, read only): a realm picker in the side bar,
  each page on the realm picked (`?realm=wildcard` opens it), its own databases, journals, live map and PvP. A new
  **Realms** page shows them side by side: online or not, bots and players online, average level, tick, memory,
  crashes and the bots of the last hours. A server without extra realms looks exactly as before.
- Fixed for the extra realms: their bots (`RNDWC…`, `RNDWR…` accounts) counted as players; "online" and the
  memory followed any worldserver.exe (all realms run the same one); the server hours added up every realm's
  uptime; a crash report (the realms share one Crashes folder) now goes to the realm that went down, and a world
  gone down without one counts as a crash too.
- **The settings are the launcher's**: it writes every .conf file again at each start, so the dashboard no longer
  edits them. The Settings page and the cards that wrote a .conf (bot arenas, the bots' chat language, turning the
  journals on) are gone; the map extraction moved to the World page. `"settingsPage": true` in dashboard.json
  brings them back for a server run without the launcher (a realm's settings then go to its `settings.json`).
- **Server health** page: tick (the world's update time), players, bots, memory, processor and crashes now, curves
  over 24 hours and 7 days, the realm's starts, stops and crash reports, and plain advice when something is off.
  Measured once a minute at almost no cost: the process figures come from Windows directly, one `server info` on
  the realm's console, never the database (`monitorEvery`, 0 turns it off).
- **Auction house** page: auctions by house, by seller (auction house bot, random bots, players), by quality and by
  kind of item, the most expensive ones, the week's curve, and the auction house bot's own commands (run a cycle,
  reload its settings, empty its auctions).
- **Game master** page, on this PC only: a message to every player (chat or screen), save every character, and for a
  player of the list kick, revive, unstuck, mute, set the level, send gold or an item, ban or unban the account,
  set its GM level. Each action is the server's own console command (the repack's console account), checked
  first and kept in `data\gm-actions.jsonl`. `"gmTools": false` in dashboard.json removes it.
- **The launcher's look**: deep navy and teal light, the gold octopus crest, the launcher's line icons, Inter and Cinzel,
  rounded glass panels; the realms keep the launcher's colours (gold CoA, violet Wildcard, orange Reborn).
- Lighter: a tab in the background asks nothing, the names shared by every realm are read once, and the public copy
  and the local network page carry every realm (`realms.json`, `stats-<key>.json`; `publicRealms` limits them).

## 2.1 (for CoA Bots 2.1)

- **Turn the journals on** writes the repack's `Settings\worldserver.conf.template`: the repack rebuilds both
  `worldserver.conf` files from it at every start, and the button looked for it in the wrong folder, so
  `Battleground.StoreStatistics.Enable` (battlegrounds on the PvP page) went back to 0 (also shipped as 2.0.1).
- When the database is down, the Armory and the other pages say so ("The database is not answering: is MySQL
  running?") instead of showing mysql.exe's warning about a password on the command line.

## 2.0 (for CoA Bots 2.0)

- **Armory** page on the dashboard: search any character, bot or player, by the start of its name and
  open its sheet (`#armory/Name`): gear in paper-doll order with quality colours, item level and
  tooltips (damage, stats, enchantment, gems), average item level, stats (saved by the server, or
  added up from the gear), professions and the latest achievements.
- Item icons: the name from `world.itemdisplayinfo_dbc` (CoA's own looks) or `ItemDisplayInfo.dbc`,
  the picture from a game client on this PC (`gameClient`, or one found beside the repack or in a usual
  folder; kept in `icons/`, never published), else from wow.zamimg.com in the browser (`"webIcons": false`
  turns that off), else the quality frame.
- Shown in the CoA Server Manager's Dashboard tab too (it displays the dashboard's own page).
- Works without extras: without the server's DBC files (`dbcDir`) names fall back to numbers, without a
  client items keep their coloured frames, and with the database down the page says so.
- Read-only, through the dashboard's own mysql client; typed names are letters (one space at most), sent as hex
  literals. The public copy and the LAN page leave the armory out.
