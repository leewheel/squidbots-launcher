"""Read and write the curated bot settings in the server's .conf files.

The dashboard was read-only until now. This module is the only thing here that
writes, and it is deliberately narrow: it edits the value of settings it already
knows about, in place, and never adds, removes or reorders a line.

Every write takes a timestamped backup of the whole file first.

Editing a .conf while the server is stopped needs no reload at all, because the
files are read at startup. That is the intended way to use this.
"""
import collections
import datetime
import os
import re
import shutil

PLAYERBOTS = "playerbots.conf"
DYNAMICXP = "dynamicxp.conf"
BOTMINDS = "mod_bot_minds.conf"

# The curated set. `when` says when a change is actually seen, in the page's terms:
#
#   "restart"   read when the server starts; a running server keeps the old value
#   "new bots"  read when a bot is first created, so existing bots keep their state
#   "reload"    read at startup and again on ".reload config"
#   "live"      used as soon as the file changes
#
# Where upstream does not document a reload path, "restart" is the promise made,
# because it is the one this panel can keep without a console.
Setting = collections.namedtuple(
    "Setting", "key file group label kind choices when help")

SETTINGS = [Setting(*row) for row in (
    ("AiPlayerbot.Enabled", PLAYERBOTS, "Population", "Bots enabled", "bool", None, "restart",
     "Master switch for the bot system. Off means no bots at all, random or otherwise."),
    ("AiPlayerbot.RandomBotAutologin", PLAYERBOTS, "Population", "Random bots log in by themselves", "bool", None, "restart",
     "Random bots log in on their own and live in the world. Off leaves only bots a player adds by hand."),
    ("AiPlayerbot.MinRandomBots", PLAYERBOTS, "Population", "Fewest random bots online", "int", None, "restart",
     "The server keeps at least this many random bots in the world."),
    ("AiPlayerbot.MaxRandomBots", PLAYERBOTS, "Population", "Most random bots online", "int", None, "restart",
     "The server never runs more random bots than this. More bots means more server load."),
    ("AiPlayerbot.BotActiveAlone", PLAYERBOTS, "Population", "Bots awake with no player near (%)", "int", None, "restart",
     "Share of bots that keep playing when no real player is around. 100 keeps them all active, at the cost of server load. 60 is what a 1000-bot realm was measured to need."),

    ("AiPlayerbot.RandomBotMinLevel", PLAYERBOTS, "Levels", "Lowest level a bot is given", "int", None, "new bots",
     "The bottom of the range new bots are rolled into."),
    ("AiPlayerbot.RandomBotMaxLevel", PLAYERBOTS, "Levels", "Highest level a bot is given", "int", None, "new bots",
     "The top of the range new bots are rolled into."),
    ("AiPlayerbot.DisableRandomLevels", PLAYERBOTS, "Levels", "Same starting level for every bot", "bool", None, "new bots",
     "On: every new bot starts at the starting level below instead of a random one. Bots still level up by playing."),
    ("AiPlayerbot.RandombotStartingLevel", PLAYERBOTS, "Levels", "Starting level", "int", None, "new bots",
     "The level every new bot starts at, when the same starting level is on."),
    ("AiPlayerbot.RandomBotMinLevelChance", PLAYERBOTS, "Levels", "Odds a new bot starts at the lowest level", "float", None, "new bots",
     "0 to 1. With random levels, this share of new bots start at the lowest level (1 means all of them). Bots that already exist are not touched."),
    ("AiPlayerbot.RandomBotMaxLevelChance", PLAYERBOTS, "Levels", "Odds a new bot starts at the highest level", "float", None, "new bots",
     "0 to 1. With random levels, this share of new bots start at the highest level. Checked before the lowest-level odds."),
    ("AiPlayerbot.RandomBotFixedLevel", PLAYERBOTS, "Levels", "Bots never level up", "bool", None, "restart",
     "On: bots stay at the level they have. Off: they gain levels by questing and killing like players."),
    ("AiPlayerbot.LevelBrackets.Enabled", PLAYERBOTS, "Levels", "Level Brackets (keep bots spread across levels)", "bool", None, "reload",
     "Every 5 minutes, moves bots between nine level ranges to keep every range populated, re-rolling a moved bot at its new level. While on, it overrides any starting level you set here."),
    ("AiPlayerbot.LevelBrackets.Dynamic.UseDynamicDistribution", PLAYERBOTS, "Levels", "Brackets follow real players", "bool", None, "reload",
     "With Level Brackets on, put more bots in the level ranges where real players are, instead of an even spread."),

    ("AiPlayerbot.RandomBotTalk", PLAYERBOTS, "Behaviour", "Canned bot chatter", "bool", None, "restart",
     "Playerbots' own built-in lines in say, yell, General and LFG. Kept off so the LLM chat below is not talked over."),
    ("AiPlayerbot.InviteChat", PLAYERBOTS, "Behaviour", "Bots announce group invites", "bool", None, "restart",
     "Bots say something in say or guild chat when they invite another bot to a group, raid or guild."),
    ("AiPlayerbot.AutoPickTalents", PLAYERBOTS, "Behaviour", "Bots spend talent points", "bool", None, "restart",
     "Bots spend their talent points themselves when they level up."),
    ("AiPlayerbot.LimitTalentsExpansion", PLAYERBOTS, "Behaviour", "Hold talents to their expansion", "bool", None, "restart",
     "Bots below 61 only use the talent rows Classic had, and below 71 the rows The Burning Crusade had."),

    # CoA Bots (mod-playerbots, branch coa). Harmless on another realm: absent keys are not shown.
    ("AiPlayerbot.CoaSpecRotations", PLAYERBOTS, "CoA Bots", "Written rotations for CoA specializations", "bool", None, "restart",
     "Bots play each Conquest of Azeroth specialization with its own written rotation. Off: they fall back to generic behaviour and none of the CoA rotation work reaches them."),
    ("AiPlayerbot.CoaClassesOnly", PLAYERBOTS, "CoA Bots", "Random bots use CoA classes only", "bool", None, "new bots",
     "New random bots are created in the Conquest of Azeroth classes only."),
    ("AiPlayerbot.CoaSmartHeal", PLAYERBOTS, "CoA Bots", "Smarter healers", "bool", None, "restart",
     "CoA healers keep their mana for healing and pick who to heal by need."),
    ("AiPlayerbot.CoaSmartTank", PLAYERBOTS, "CoA Bots", "Damage dealers let the tank open", "bool", None, "restart",
     "In a group with a tank, CoA damage dealers wait for the tank to take the target first."),
    ("AiPlayerbot.CoaTankOpenerSeconds", PLAYERBOTS, "CoA Bots", "Longest wait for the tank (seconds)", "int", None, "reload",
     "With the setting above: how long a damage dealer waits on a target no tank has touched, then goes all out. 0: no wait."),
    ("AiPlayerbot.CoaExcludedSpecializations", PLAYERBOTS, "CoA Bots", "Specializations bots never use", "ids", None, "restart",
     "Specialization numbers separated by commas. 99 (Bloodmage Eternal) is left out by default: it cannot taunt until the core grants its form."),
    ("AiPlayerbot.CoaGroupTelemetry", PLAYERBOTS, "CoA Bots", "Group fight report in CoaBots.log", "bool", None, "restart",
     "Writes a report at the end of every fight of a group with a real player in it (health, deaths, healing, mana). For measuring; off on a normal realm."),
    ("AiPlayerbot.CoaLfgBots", PLAYERBOTS, "CoA Bots", "Bots answer \"lfg bot\" in chat", "bool", None, "reload",
     "A player who says \"lfg bot heal\", \"lfg bot tank\" or \"lfg bot\" in a listened channel is whispered by free bots able to play those roles."),

    # The live view of this dashboard: mod-playerbots (branch coa) writes a snapshot of every bot.
    ("AiPlayerbot.CoaStatusFile", PLAYERBOTS, "Dashboard live view", "Live status file", "quoted", None, "reload",
     "Where the server writes each bot's health, power and current action for this dashboard's map and cards. "
     "Put it next to CoaBots.log (logs\\bot-status.json) and the dashboard finds it by itself. Empty: not written."),
    ("AiPlayerbot.CoaStatusIntervalSeconds", PLAYERBOTS, "Dashboard live view", "Refresh every (seconds)", "int", None, "reload",
     "How often the live status file is rewritten. Under a millisecond of server time per snapshot with 1000 bots."),

    # Channels and bot chat. Conquest of Azeroth numbers and names its channels differently from a
    # stock client: with the stock values bot broadcasts are dropped or land in the wrong channel.
    ("AiPlayerbot.ZoneChannelId", PLAYERBOTS, "Channels and chat", "Zone channel number", "int", None, "restart",
     "The number of the Zone channel. Conquest of Azeroth uses 3, not the stock 1."),
    ("AiPlayerbot.BroadcastWorldChannelName", PLAYERBOTS, "Channels and chat", "Realm-wide channel name", "quoted", None, "restart",
     "Conquest of Azeroth calls it Ascension. Until this matches, every broadcast meant for it is dropped."),
    ("AiPlayerbot.BroadcastToWorldGlobalChance", PLAYERBOTS, "Channels and chat", "Bot chatter in the realm-wide channel", "int", None, "restart",
     "0 to 30000; 0 keeps bots out of the realm-wide channel, which everybody reads. Their chatter belongs in Zone."),
    ("AiPlayerbot.BotTextLocale", PLAYERBOTS, "Channels and chat", "Language of the bots' chat", "choice",
     ["0", "2", "6"], "restart",
     "The language of everything bots say on their own: channels, say, whispers, replies (the ai_playerbot_texts lines). "
     "English, Français or Español; a player who writes in another language is answered in theirs (IA MIND+)."),
    ("AiPlayerbot.BotsWhisperPublic", PLAYERBOTS, "Channels and chat", "Bots whisper unasked", "bool", None, "restart",
     "On: bots whisper a player who writes in a channel, and tell their master every potion and buff. Off: a word in a channel no longer brings a wall of whispers."),
    ("AiPlayerbot.PublicReplyChance", PLAYERBOTS, "Channels and chat", "Bots answering a channel message (%)", "int", None, "restart",
     "How many of the bots that read a player's channel message may answer. High values bury the player; a bot called by name always answers."),

    ("Dynamic.XP.Preset", DYNAMICXP, "Experience", "Realm XP rate", "choice", ["0", "1", "3", "5", "7"], "reload",
     "XP multiplier for every character that has not picked its own: 1 is normal, 3, 5 or 7 times as fast, or 0 for the per-level curve."),
    ("Dynamic.XP.Preset.PlayerChoice", DYNAMICXP, "Experience", "Players may pick their own rate", "bool", None, "reload",
     "Lets any player change their own rate with .xp 1, 3, 5, 7 or dynamic. Off: game masters only."),
    ("Dynamic.XP.Rate", DYNAMICXP, "Experience", "Per-level XP curve available", "bool", None, "reload",
     "Turns on the per-level XP curve (faster at higher levels) that rate 0 and .xp dynamic use."),

    # Bot LLM chat, from mod-bot-minds. `.botminds reload` re-reads the file, but
    # "restart" is the promise this panel can keep without a console.
    ("BotMinds.Enable", BOTMINDS, "Bot chat (LLM)", "LLM chat on", "bool", None, "restart",
     "Bots write their own lines with the local language model. Off: they stay quiet (canned chatter is also off)."),
    ("BotMinds.Model", BOTMINDS, "Bot chat (LLM)", "Language model", "text", None, "restart",
     "The Ollama model that writes bot lines. It must support tool calls."),
    ("BotMinds.Url", BOTMINDS, "Bot chat (LLM)", "Ollama address", "text", None, "restart",
     "Where Ollama is listening. The default is this machine."),
    ("BotMinds.SayDistance", BOTMINDS, "Bot chat (LLM)", "Earshot in yards", "float", None, "restart",
     "How far away a bot hears say and yell, and how far it looks for something to remark on."),
    ("BotMinds.Route.HandleChannel", BOTMINDS, "Bot chat (LLM)", "Answer in General, Trade and LFG", "bool", None, "restart",
     "Bots answer in the numbered channels as well as in say and party."),
    ("BotMinds.ReplyChance.Say", BOTMINDS, "Bot chat (LLM)", "Chance to answer you nearby (%)", "int", None, "restart",
     "Out of 100: how often a bot answers something said near it."),
    ("BotMinds.ReplyChance.Channel", BOTMINDS, "Bot chat (LLM)", "Chance to answer in channels (%)", "int", None, "restart",
     "Out of 100: how often a channel message gets an answer from a bot."),
    ("BotMinds.ReplyChance.BotToBot", BOTMINDS, "Bot chat (LLM)", "Chance bots answer each other (%)", "int", None, "restart",
     "Out of 100: how often a bot picks up another bot's line. Only happens where a real player can see it."),
    ("BotMinds.Ambient.Chance", BOTMINDS, "Bot chat (LLM)", "Idle chatter (%)", "int", None, "restart",
     "Out of 100: how often a bot near a real player says something unprompted."),
    ("BotMinds.Ambient.Channel.General", BOTMINDS, "Bot chat (LLM)", "Idle chatter in General", "bool", None, "restart",
     "Unprompted bot lines may go to General."),
    ("BotMinds.Ambient.Channel.Trade", BOTMINDS, "Bot chat (LLM)", "Idle chatter in Trade", "bool", None, "restart",
     "Unprompted bot lines may go to Trade, in cities."),
    ("BotMinds.WorkerThreads", BOTMINDS, "Bot chat (LLM)", "Lines written at once", "int", None, "restart",
     "How many bot lines the model writes at the same time. Higher answers faster but loads the machine."),
    ("BotMinds.Limits.MaxCallsPerMinute", BOTMINDS, "Bot chat (LLM)", "Lines per minute, whole realm", "int", None, "restart",
     "A ceiling on model calls per minute across every bot. 0 removes the ceiling."),

    ("AiPlayerbot.RandomBotAutoJoinBGRatedArena2v2Count", PLAYERBOTS, "PvP", "Rated 2v2 arenas the bots keep going", "int", None, "restart",
     "How many rated 2v2 matches random bots keep running at once. 0 means no bot arenas in 2v2. Bots need level 60 and an arena team."),
    ("AiPlayerbot.RandomBotAutoJoinBGRatedArena3v3Count", PLAYERBOTS, "PvP", "Rated 3v3 arenas the bots keep going", "int", None, "restart",
     "How many rated 3v3 matches random bots keep running at once. 0 means no bot arenas in 3v3."),
    ("AiPlayerbot.RandomBotAutoJoinBGRatedArena5v5Count", PLAYERBOTS, "PvP", "Rated 5v5 arenas the bots keep going", "int", None, "restart",
     "How many rated 5v5 matches random bots keep running at once. 0 means no bot arenas in 5v5."),
)]

BY_KEY = {entry.key: entry for entry in SETTINGS}

# The same words in French, for the page: group names, then {key: (label, help)}. A test keeps the two lists alike.
GROUPS_FR = {"Population": "Population", "Levels": "Niveaux", "Behaviour": "Comportement", "CoA Bots": "CoA Bots", "Dashboard live view": "Vue en direct du dashboard",
             "Channels and chat": "Canaux et discussion", "Experience": "Expérience", "Bot chat (LLM)": "Discussion des bots (LLM)", "PvP": "JcJ"}
SETTINGS_FR = {
    "AiPlayerbot.Enabled": ("Bots activés", "L'interrupteur général des bots. Non : aucun bot, aléatoire ou pas."),
    "AiPlayerbot.RandomBotAutologin": ("Les bots aléatoires se connectent seuls", "Les bots aléatoires se connectent d'eux-mêmes et vivent dans le monde. Non : seulement les bots qu'un joueur ajoute à la main."),
    "AiPlayerbot.MinRandomBots": ("Bots aléatoires en ligne, au moins", "Le serveur garde au moins ce nombre de bots aléatoires dans le monde."),
    "AiPlayerbot.MaxRandomBots": ("Bots aléatoires en ligne, au plus", "Le serveur ne dépasse jamais ce nombre de bots aléatoires. Plus de bots, plus de charge."),
    "AiPlayerbot.BotActiveAlone": ("Bots éveillés sans joueur à côté (%)", "La part des bots qui continuent à jouer quand aucun vrai joueur n'est là. 100 les garde tous actifs, au prix de la charge du serveur. 60 est ce qu'il a fallu, mesuré, à un royaume de 1000 bots."),
    "AiPlayerbot.RandomBotMinLevel": ("Niveau le plus bas donné à un bot", "Le bas de la fourchette où les nouveaux bots sont tirés."),
    "AiPlayerbot.RandomBotMaxLevel": ("Niveau le plus haut donné à un bot", "Le haut de la fourchette où les nouveaux bots sont tirés."),
    "AiPlayerbot.DisableRandomLevels": ("Même niveau de départ pour tous les bots", "Oui : chaque nouveau bot commence au niveau de départ ci-dessous, pas à un niveau au hasard. Les bots montent toujours en jouant."),
    "AiPlayerbot.RandombotStartingLevel": ("Niveau de départ", "Le niveau où commence chaque nouveau bot, quand le même niveau de départ est choisi."),
    "AiPlayerbot.RandomBotMinLevelChance": ("Chances qu'un nouveau bot commence au niveau le plus bas", "De 0 à 1. Avec des niveaux au hasard, cette part des nouveaux bots commence au niveau le plus bas (1 : tous). Les bots déjà créés ne changent pas."),
    "AiPlayerbot.RandomBotMaxLevelChance": ("Chances qu'un nouveau bot commence au niveau le plus haut", "De 0 à 1. Avec des niveaux au hasard, cette part des nouveaux bots commence au niveau le plus haut. Regardé avant les chances du niveau le plus bas."),
    "AiPlayerbot.RandomBotFixedLevel": ("Les bots ne montent jamais de niveau", "Oui : les bots restent à leur niveau. Non : ils en gagnent par les quêtes et les combats, comme les joueurs."),
    "AiPlayerbot.LevelBrackets.Enabled": ("Tranches de niveaux (garder des bots à tous les niveaux)", "Toutes les 5 minutes, déplace des bots entre neuf tranches de niveaux pour qu'aucune ne soit vide, et refait chaque bot déplacé à son nouveau niveau. Tant que c'est actif, cela l'emporte sur tout niveau de départ réglé ici."),
    "AiPlayerbot.LevelBrackets.Dynamic.UseDynamicDistribution": ("Les tranches suivent les vrais joueurs", "Avec les tranches de niveaux, met plus de bots aux niveaux où sont les vrais joueurs, au lieu d'une répartition égale."),
    "AiPlayerbot.RandomBotTalk": ("Bavardage tout prêt des bots", "Les phrases d'origine de Playerbots en dire, crier, Général et recherche de groupe. Coupé pour ne pas couvrir la discussion LLM ci-dessous."),
    "AiPlayerbot.InviteChat": ("Les bots annoncent leurs invitations", "Les bots le disent, en dire ou en guilde, quand ils invitent un autre bot dans un groupe, un raid ou une guilde."),
    "AiPlayerbot.AutoPickTalents": ("Les bots dépensent leurs points de talent", "Les bots placent eux-mêmes leurs points de talent en montant de niveau."),
    "AiPlayerbot.LimitTalentsExpansion": ("Limiter les talents à leur extension", "Sous le niveau 61, les bots n'utilisent que les lignes de talents de Classic, et sous le 71 celles de The Burning Crusade."),
    "AiPlayerbot.CoaSpecRotations": ("Rotations écrites pour les spécialisations CoA", "Les bots jouent chaque spécialisation de Conquest of Azeroth avec sa propre rotation écrite. Non : ils jouent de façon générique et ne profitent d'aucune rotation CoA."),
    "AiPlayerbot.CoaClassesOnly": ("Classes CoA seulement pour les bots aléatoires", "Les nouveaux bots aléatoires ne sont créés que dans les classes de Conquest of Azeroth."),
    "AiPlayerbot.CoaSmartHeal": ("Soigneurs plus malins", "Les soigneurs CoA gardent leur mana pour soigner et choisissent qui soigner selon le besoin."),
    "AiPlayerbot.CoaSmartTank": ("Les DPS laissent le tank commencer", "Dans un groupe avec un tank, les DPS CoA attendent qu'il prenne la cible d'abord."),
    "AiPlayerbot.CoaTankOpenerSeconds": ("Attente du tank, au plus (secondes)", "Avec le réglage du dessus : le temps qu'un DPS attend sur une cible qu'aucun tank n'a touchée, avant d'y aller à fond. 0 : pas d'attente."),
    "AiPlayerbot.CoaExcludedSpecializations": ("Spécialisations jamais prises par les bots", "Numéros de spécialisation séparés par des virgules. 99 (Bloodmage Eternal) est écartée par défaut : elle ne peut pas provoquer tant que le cœur ne donne pas sa forme."),
    "AiPlayerbot.CoaGroupTelemetry": ("Compte rendu des combats de groupe dans CoaBots.log", "Écrit un compte rendu à la fin de chaque combat d'un groupe avec un vrai joueur (vie, morts, soins, mana). Pour mesurer ; coupé sur un royaume normal."),
    "AiPlayerbot.CoaLfgBots": ("Les bots répondent à « lfg bot » dans la discussion", "Un joueur qui dit « lfg bot heal », « lfg bot tank » ou « lfg bot » dans un canal écouté reçoit un message des bots libres capables de ces rôles."),
    "AiPlayerbot.CoaStatusFile": ("Fichier d'état en direct", "Où le serveur écrit la vie, la ressource et l'action en cours de chaque bot, pour la carte et les fiches de ce dashboard. À côté de CoaBots.log (logs\\bot-status.json), le dashboard le trouve seul. Vide : pas écrit."),
    "AiPlayerbot.CoaStatusIntervalSeconds": ("Mise à jour toutes les (secondes)", "À quel rythme le fichier d'état est réécrit. Moins d'une milliseconde du serveur à chaque fois avec 1000 bots."),
    "AiPlayerbot.ZoneChannelId": ("Numéro du canal de zone", "Le numéro du canal de zone. Conquest of Azeroth utilise 3, pas le 1 d'origine."),
    "AiPlayerbot.BroadcastWorldChannelName": ("Nom du canal de tout le royaume", "Conquest of Azeroth l'appelle Ascension. Tant que le nom diffère, tout message qui lui est destiné est perdu."),
    "AiPlayerbot.BroadcastToWorldGlobalChance": ("Bavardage des bots dans le canal du royaume", "De 0 à 30000 ; 0 garde les bots hors du canal du royaume, que tout le monde lit. Leur bavardage va dans le canal de zone."),
    "AiPlayerbot.BotTextLocale": ("Langue des bots", "La langue de tout ce que les bots disent d'eux-mêmes : canaux, dire, messages privés, réponses (les lignes ai_playerbot_texts). English, Français ou Español ; un joueur qui écrit dans une autre langue reçoit la réponse dans la sienne (IA MIND+)."),
    "AiPlayerbot.BotsWhisperPublic": ("Les bots chuchotent sans qu'on leur demande", "Oui : les bots chuchotent à un joueur qui écrit dans un canal, et annoncent à leur maître chaque potion et amélioration. Non : un mot dans un canal n'attire plus un mur de messages."),
    "AiPlayerbot.PublicReplyChance": ("Bots qui répondent à un message de canal (%)", "Combien, parmi les bots qui lisent le message d'un joueur dans un canal, peuvent répondre. Trop haut, le joueur est noyé ; un bot appelé par son nom répond toujours."),
    "Dynamic.XP.Preset": ("Vitesse d'expérience du royaume", "Le multiplicateur d'expérience de tout personnage qui n'a pas choisi le sien : 1 est normal, 3, 5 ou 7 fois plus vite, ou 0 pour la courbe par niveau."),
    "Dynamic.XP.Preset.PlayerChoice": ("Les joueurs choisissent leur vitesse", "Chaque joueur peut changer sa propre vitesse avec .xp 1, 3, 5, 7 ou dynamic. Non : les maîtres de jeu seulement."),
    "Dynamic.XP.Rate": ("Courbe d'expérience par niveau disponible", "Active la courbe par niveau (plus rapide aux hauts niveaux) qu'utilisent la vitesse 0 et .xp dynamic."),
    "BotMinds.Enable": ("Discussion LLM activée", "Les bots écrivent leurs propres phrases avec le modèle de langage local. Non : ils se taisent (le bavardage tout prêt est coupé aussi)."),
    "BotMinds.Model": ("Modèle de langage", "Le modèle Ollama qui écrit les phrases des bots. Il doit gérer les appels d'outils."),
    "BotMinds.Url": ("Adresse d'Ollama", "Où Ollama écoute. Par défaut, cette machine."),
    "BotMinds.SayDistance": ("Portée d'écoute en mètres du jeu", "Jusqu'où un bot entend dire et crier, et jusqu'où il cherche quelque chose à commenter."),
    "BotMinds.Route.HandleChannel": ("Répondre dans Général, Commerce et recherche de groupe", "Les bots répondent dans les canaux numérotés comme en dire et en groupe."),
    "BotMinds.ReplyChance.Say": ("Chances de te répondre à côté (%)", "Sur 100 : à quelle fréquence un bot répond à ce qui est dit près de lui."),
    "BotMinds.ReplyChance.Channel": ("Chances de répondre dans les canaux (%)", "Sur 100 : à quelle fréquence un message de canal reçoit la réponse d'un bot."),
    "BotMinds.ReplyChance.BotToBot": ("Chances que les bots se répondent (%)", "Sur 100 : à quelle fréquence un bot rebondit sur la phrase d'un autre. Seulement là où un vrai joueur peut le voir."),
    "BotMinds.Ambient.Chance": ("Bavardage spontané (%)", "Sur 100 : à quelle fréquence un bot près d'un vrai joueur dit quelque chose de lui-même."),
    "BotMinds.Ambient.Channel.General": ("Bavardage spontané dans Général", "Les phrases spontanées des bots peuvent aller dans Général."),
    "BotMinds.Ambient.Channel.Trade": ("Bavardage spontané dans Commerce", "Les phrases spontanées des bots peuvent aller dans Commerce, en ville."),
    "BotMinds.WorkerThreads": ("Phrases écrites en même temps", "Combien de phrases le modèle écrit à la fois. Plus haut : des réponses plus rapides, mais une machine plus chargée."),
    "BotMinds.Limits.MaxCallsPerMinute": ("Phrases par minute, tout le royaume", "Le plus d'appels au modèle par minute, tous bots réunis. 0 enlève la limite."),
    "AiPlayerbot.RandomBotAutoJoinBGRatedArena2v2Count": ("Arènes cotées 2v2 tenues par les bots", "Combien de combats cotés 2v2 les bots aléatoires gardent en cours à la fois. 0 : pas d'arène de bots en 2v2. Il faut des bots de niveau 60 avec une équipe d'arène."),
    "AiPlayerbot.RandomBotAutoJoinBGRatedArena3v3Count": ("Arènes cotées 3v3 tenues par les bots", "Combien de combats cotés 3v3 les bots aléatoires gardent en cours à la fois. 0 : pas d'arène de bots en 3v3."),
    "AiPlayerbot.RandomBotAutoJoinBGRatedArena5v5Count": ("Arènes cotées 5v5 tenues par les bots", "Combien de combats cotés 5v5 les bots aléatoires gardent en cours à la fois. 0 : pas d'arène de bots en 5v5."),
}


# What a choice means, for the page. The value is what the .conf holds.
CHOICE_LABELS = {
    # the launcher's 3 (user, 02/12); -1 is shown as English, another value already set as it is, both kept
    "AiPlayerbot.BotTextLocale": {"0": "English", "2": "Français", "6": "Español"},
}

# Settings a .conf may not have yet (mod-playerbots reads them, its .conf.dist did not list them):
# shown with their default, and added at the end of the file the first time they are changed.
# Every other setting is only ever edited in place.
ADDABLE = {
    "AiPlayerbot.BotTextLocale": ("-1", [
        "AiPlayerbot.BotTextLocale",
        "    Description: Language of the bots' own lines (ai_playerbot_texts).",
        "                 -1 follows the game client of the players online; 0 enUS, 1 koKR, 2 frFR,",
        "                 3 deDE, 4 zhCN, 5 zhTW, 6 esES, 7 esMX, 8 ruRU forces one.",
        "    Default:     -1 (added by the SquidBots dashboard)"]),
}

_CHANCES = ["AiPlayerbot.RandomBotMinLevelChance", "AiPlayerbot.RandomBotMaxLevelChance"]
_LLM = [s.key for s in SETTINGS if s.file == BOTMINDS and s.key != "BotMinds.Enable"]

# When every "if" setting has the given value, each "warn" setting shows the text.
# The page evaluates this same table as values are edited, so the rules live once.
OVERRIDES = [
    {"if": {"AiPlayerbot.LevelBrackets.Enabled": "1"},
     "warn": _CHANCES + ["AiPlayerbot.DisableRandomLevels", "AiPlayerbot.RandombotStartingLevel"],
     "text": "Level Brackets is on: every 5 minutes it moves bots between level ranges, so "
             "starting levels do not last. Turn Level Brackets off for this to stick."},
    {"if": {"AiPlayerbot.DisableRandomLevels": "0"},
     "warn": ["AiPlayerbot.RandombotStartingLevel"],
     "text": "Only used while \"Same starting level for every bot\" is on."},
    {"if": {"AiPlayerbot.DisableRandomLevels": "1"},
     "warn": _CHANCES,
     "text": "Ignored while \"Same starting level for every bot\" is on."},
    {"if": {"AiPlayerbot.LevelBrackets.Enabled": "0"},
     "warn": ["AiPlayerbot.LevelBrackets.Dynamic.UseDynamicDistribution"],
     "text": "Only used while Level Brackets is on."},
    {"if": {"Dynamic.XP.Preset": "0", "Dynamic.XP.Rate": "0"},
     "warn": ["Dynamic.XP.Preset"],
     "text": "Rate 0 means the per-level curve, which is switched off below, so this gives normal XP."},
    {"if": {"BotMinds.Route.HandleChannel": "0"},
     "warn": ["BotMinds.ReplyChance.Channel"],
     "text": "Bots do not answer in channels at all while \"Answer in General, Trade and LFG\" is off."},
    {"if": {"BotMinds.Enable": "0"},
     "warn": _LLM,
     "text": "LLM chat is off, so this has no effect."},
]

OVERRIDES_FR = [
    "Les tranches de niveaux sont actives : toutes les 5 minutes elles déplacent des bots d'une tranche à l'autre, les niveaux de départ ne durent donc pas. Coupe-les pour que ce réglage tienne.",
    "Sert seulement avec « Même niveau de départ pour tous les bots ».",
    "Ignoré tant que « Même niveau de départ pour tous les bots » est actif.",
    "Sert seulement quand les tranches de niveaux sont actives.",
    "La vitesse 0 est la courbe par niveau, coupée plus bas : cela donne donc l'expérience normale.",
    "Les bots ne répondent dans aucun canal tant que « Répondre dans Général, Commerce et recherche de groupe » est coupé.",
    "La discussion LLM est coupée, ce réglage ne fait donc rien.",
]
for _rule, _text in zip(OVERRIDES, OVERRIDES_FR):
    _rule["fr"] = {"text": _text}

# A recipe is a named set of changes, shown as a before and after list first.
RECIPES = [
    {"id": "fresh-level-1",
     "title": "Fresh world: every bot starts at level 1",
     "summary": "New bots start at level 1 in their starting zones and level up by playing. "
                "Level Brackets is turned off so nothing moves them afterwards.",
     "changes": {"AiPlayerbot.DisableRandomLevels": "1",
                 "AiPlayerbot.RandombotStartingLevel": "1",
                 "AiPlayerbot.LevelBrackets.Enabled": "0"},
     "after": "Takes effect for new bots after a restart. Bots that already exist keep their "
              "level until they are re-created."},
    {"id": "spread-levels",
     "title": "Mixed levels: bots spread from 1 to max",
     "summary": "The repack's own setup: random starting levels, and Level Brackets keeping "
                "every level range populated, weighted towards where real players are.",
     "changes": {"AiPlayerbot.DisableRandomLevels": "0",
                 "AiPlayerbot.LevelBrackets.Enabled": "1",
                 "AiPlayerbot.LevelBrackets.Dynamic.UseDynamicDistribution": "1"},
     "after": "Level Brackets starts moving bots within 5 minutes of a restart."},
]
RECIPES.insert(0, {
    "id": "coa-v14",
    "title": "CoA Bots v1.4: the recommended settings",
    "summary": "What the v1.4 release ships: 200 bots, 60% awake, Conquest of Azeroth's channel number "
               "and name, no whisper flood, the written rotations on and Bloodmage Eternal left out.",
    "changes": {"AiPlayerbot.MinRandomBots": "200", "AiPlayerbot.MaxRandomBots": "200",
                "AiPlayerbot.BotActiveAlone": "60",
                "AiPlayerbot.ZoneChannelId": "3", "AiPlayerbot.BroadcastWorldChannelName": "Ascension",
                "AiPlayerbot.BroadcastToWorldGlobalChance": "0",
                "AiPlayerbot.BotsWhisperPublic": "0", "AiPlayerbot.PublicReplyChance": "5",
                "AiPlayerbot.CoaSpecRotations": "1", "AiPlayerbot.CoaExcludedSpecializations": "99",
                "AiPlayerbot.CoaGroupTelemetry": "0", "AiPlayerbot.CoaLfgBots": "1"},
    "after": "Takes effect at the next server start."})
RECIPES_FR = {
    "coa-v14": {"title": "CoA Bots v1.4 : les réglages conseillés",
                "summary": "Ce que livre la v1.4 : 200 bots, 60 % éveillés, le numéro et le nom de canal de Conquest of Azeroth, pas de flot de messages privés, "
                           "les rotations écrites actives et Bloodmage Eternal écartée.",
                "after": "Prend effet au prochain démarrage du serveur."},
    "fresh-level-1": {"title": "Monde neuf : tous les bots commencent au niveau 1",
                      "summary": "Les nouveaux bots commencent au niveau 1 dans leurs zones de départ et montent en jouant. Les tranches de niveaux sont coupées pour que rien ne les déplace ensuite.",
                      "after": "Prend effet pour les nouveaux bots après un redémarrage. Les bots déjà créés gardent leur niveau jusqu'à ce qu'ils soient recréés."},
    "spread-levels": {"title": "Niveaux mélangés : des bots du niveau 1 au maximum",
                      "summary": "Le réglage du repack lui-même : des niveaux de départ au hasard, et les tranches de niveaux qui gardent du monde partout, surtout là où sont les vrais joueurs.",
                      "after": "Les tranches de niveaux commencent à déplacer des bots dans les 5 minutes après un redémarrage."},
}
for _recipe in RECIPES:
    _recipe["fr"] = RECIPES_FR[_recipe["id"]]
_RECIPES = {recipe["id"]: recipe for recipe in RECIPES}


def override_warnings(settings):
    """{key: [warning, ...]} for the given settings (read_settings rows)."""
    current = {row["key"]: row["value"] for row in settings}
    out = {}
    for rule in OVERRIDES:
        if all(current.get(key) == value for key, value in rule["if"].items()):
            for key in rule["warn"]:
                out.setdefault(key, []).append(rule["text"])
    return out


def recipe_diff(settings, recipe_id):
    """The rows a recipe would change: [{key, label, from, to}]. KeyError if unknown."""
    recipe = _RECIPES[recipe_id]
    current = {row["key"]: row["value"] for row in settings}
    return [{"key": key, "label": BY_KEY[key].label, "from": current.get(key), "to": value}
            for key, value in recipe["changes"].items() if current.get(key) != value]

# A setting line looks like "Key.Name = value", optionally indented.
def _line_re(key):
    # Spaces and tabs only: \s would reach across the line end and eat the blank line after it.
    return re.compile(r"^([ \t]*%s[ \t]*=[ \t]*)([^\r\n]*?)([ \t]*)(?=\r?$)" % re.escape(key), re.M)


def config_dir(repack_root, bots=True):
    """Where the module .conf files live. The bots server has its own set."""
    if bots:
        return os.path.join(repack_root, "CoA-Bots", "Core", "configs", "modules")
    return os.path.join(repack_root, "Core", "configs", "modules")


def read_settings(conf_dir):
    """Current value of every curated setting. Missing files and keys are reported,
    not raised: the dashboard has to work on a half-configured install too."""
    cache = {}
    out = []
    for key, filename, group, label, kind, choices, when, help_text in SETTINGS:
        if filename not in cache:
            path = os.path.join(conf_dir, filename)
            try:
                cache[filename] = open(path, encoding="utf-8-sig", errors="replace").read()
            except OSError:
                cache[filename] = None
        text = cache[filename]
        value, present = None, False
        if text is not None:
            match = _line_re(key).search(text)
            if match:
                value, present = match.group(2).strip(), True
                if kind == "quoted" and len(value) >= 2 and value[0] == value[-1] == '"':
                    value = value[1:-1]
            elif key in ADDABLE:
                value, present = ADDABLE[key][0], True       # the module's default until it is written
        out.append({"key": key, "file": filename, "group": group, "label": label,
                    "kind": kind, "choices": choices, "when": when, "help": help_text,
                    "value": value, "present": present, "labels": CHOICE_LABELS.get(key),
                    "fr": {"group": GROUPS_FR[group], "label": SETTINGS_FR[key][0], "help": SETTINGS_FR[key][1]}})
    return out


def validate(key, value):
    """Return an error string, or None when the value is acceptable."""
    entry = BY_KEY.get(key)
    if not entry:
        return "unknown setting"
    kind, choices = entry[4], entry[5]
    text = str(value).strip()
    if text == "" and kind != "quoted":
        return "value is empty"
    if kind == "bool":
        if text not in ("0", "1"):
            return "expected 0 or 1"
    elif kind == "int":
        if not re.match(r"^-?\d+$", text):
            return "expected a whole number"
    elif kind == "float":
        if not re.match(r"^-?\d+(\.\d+)?$", text):
            return "expected a number"
    elif kind == "ids":
        if not re.match(r"^\d+(\s*,\s*\d+)*$", text):
            return "expected numbers separated by commas"
    elif kind == "quoted":
        if '"' in text or len(text) > 100:
            return "a name without quotes, at most 100 characters"
    elif kind == "text":
        if len(text) > 200:
            return "value is too long"
    elif kind == "choice":
        if text not in (choices or []):
            return "expected one of %s" % ", ".join(choices or [])
    if "\n" in text or "\r" in text:
        return "value may not span lines"
    return None


def apply_settings(conf_dir, changes, backup_dir):
    """Write `changes` ({key: value}) into the .conf files.

    Backs up each file it touches first. Returns (written, backups, errors).
    Nothing is written if any value fails validation, so a bad field cannot leave
    the configuration half applied.
    """
    errors = {}
    for key, value in changes.items():
        problem = validate(key, value)
        if problem:
            errors[key] = problem
    if errors:
        return {}, [], errors

    by_file = {}
    for key, value in changes.items():
        text = str(value).strip()
        if BY_KEY[key].kind == "quoted":
            text = '"%s"' % text
        by_file.setdefault(BY_KEY[key].file, {})[key] = text

    stamp = datetime.datetime.now().strftime("%Y-%m-%d_%H%M%S")
    written, backups = {}, []

    for filename, pairs in by_file.items():
        path = os.path.join(conf_dir, filename)
        if not os.path.exists(path):
            errors[filename] = "file not found: %s" % path
            continue
        # newline="" keeps CRLF as it is, and plain utf-8 keeps a BOM as a character: the file
        # comes back byte for byte apart from the values changed.
        with open(path, encoding="utf-8", errors="replace", newline="") as handle:
            text = handle.read()

        updated = text
        missing = []
        for key, value in pairs.items():
            pattern = _line_re(key)
            if not pattern.search(updated):
                if key in ADDABLE:
                    # A documented block at the end of the file, in the file's own line endings.
                    newline = "\r\n" if "\r\n" in updated else "\n"
                    block = ["", "#"] + ["#    " + line for line in ADDABLE[key][1]] + ["#", "", "%s = %s" % (key, value), ""]
                    updated = updated.rstrip("\r\n") + newline + newline.join(block)
                    continue
                missing.append(key)
                continue
            updated = pattern.sub(lambda m: m.group(1) + value + m.group(3), updated, count=1)
        for key in missing:
            errors[key] = "setting not found in %s" % filename
        if missing or updated == text:
            if not missing:
                written[filename] = 0
            continue

        os.makedirs(backup_dir, exist_ok=True)
        backup = os.path.join(backup_dir, "%s.%s.bak" % (filename, stamp))
        shutil.copy2(path, backup)
        backups.append(backup)

        with open(path, "w", encoding="utf-8", newline="") as handle:
            handle.write(updated)
        written[filename] = len(pairs)

    return written, backups, errors


# The journals some cards read (chat feed, most talkative, notable finds, spells cast, and the
# battleground tables of the PvP page). A server
# without these lines in worldserver.conf writes none of them, so those cards stay empty.
# AzerothCore refuses a key written twice, so a line already there is changed in place, never repeated.
LOG_LINES = [
    # What the bots say: the module writes it on its own logger (a bot sends no chat packet, so the
    # core's chat log never sees it).
    ("Appender.Chat", "2,4,1,Chat.log,a"),
    ("Logger.playerbots.chat", "4,Chat"),
    # What the players say (chat_log.cpp), for the staff's Live chat: without it only the bots show (the user, 05/12).
    # One line per kind, not Logger.chat, which would also pour the addons' messages (chat.addon.*) into Chat.log.
    ("ChatLog.Enable", "1"),
] + [("Logger.chat." + kind, "4,Chat") for kind in
     ("say", "emote", "yell", "whisper", "party", "raid", "bg", "guild", "guild.officer", "channel")] + [
    ("Appender.BotLoot", "2,4,1,BotLoot.log,a"),
    ("Logger.playerbots.loot", "4,BotLoot"),
    ("Appender.CoaBots", "2,4,1,CoaBots.log,a"),
    ("Logger.playerbots.coa", "4,CoaBots"),
    ("Battleground.StoreStatistics.Enable", "1"),
]
WORLDSERVER = "worldserver.conf"


def worldserver_conf(conf_dir):
    """worldserver.conf sits one folder above the module configs."""
    return os.path.join(os.path.dirname(os.path.normpath(conf_dir)), WORLDSERVER)


def _log_line_ok(key, value):
    if value is None:
        return False
    if key == "Battleground.StoreStatistics.Enable":
        return value.strip() == "1"
    # Appender "type,level,..." and Logger "level,appenders": level 0 turns them off.
    return not value.strip().startswith("0")


def worldserver_template(conf_dir):
    """Settings/worldserver.conf.template of a server that writes worldserver.conf anew at every start,
    else None: <root>/Core/configs/modules (the CoA Server Manager, the repack's own server) or
    <root>/CoA-Bots/Core/configs/modules (the CoA Bots server, whose worldserver.conf is copied from the
    repack's at every start)."""
    folder = os.path.normpath(conf_dir)
    for _level in range(4):
        folder = os.path.dirname(folder)
        path = os.path.join(folder, "Settings", WORLDSERVER + ".template")
        if os.path.exists(path):
            return path
    return None


def _log_values(path):
    found = {}
    for line in open(path, encoding="utf-8", errors="replace"):
        m = re.match(r"^\s*([A-Za-z0-9_.]+)\s*=\s*(.*?)\s*$", line)
        if m:
            found[m.group(1)] = m.group(2).strip('"')
    return found


def log_setup(conf_dir):
    """{file, present, missing: [keys]} for the journal lines of worldserver.conf, or of its template
    when there is one: that is what the next start will use."""
    template, live = worldserver_template(conf_dir), worldserver_conf(conf_dir)
    files = [path for path in (template, live) if path and os.path.exists(path)]
    if not files:
        return {"file": WORLDSERVER, "present": False, "missing": [key for key, _ in LOG_LINES]}
    # A line counts when either file has it: the CoA Bots launcher adds the journal lines to the copy it
    # makes at every start, so they are in worldserver.conf and not in the template.
    found = [_log_values(path) for path in files]
    return {"file": os.path.basename(files[0]), "present": True,
            "missing": [key for key, _ in LOG_LINES if not any(_log_line_ok(key, values.get(key)) for values in found)]}


# The one journal line nothing else sets: CoA Bots writes its loggers into worldserver.conf at every start, not this.
BG_STATISTICS = [("Battleground.StoreStatistics.Enable", "1")]
# The players' chat in Chat.log (chat_log.cpp): nothing else sets it either, the launcher's own copy included.
PLAYERS_CHAT = [(key, value) for key, value in LOG_LINES
                if key in ("Appender.Chat", "ChatLog.Enable") or key.startswith("Logger.chat.")]


def players_chat(conf_dir):
    """{"recorded": the running server writes the players' chat, "next": its next start will too, "missing": keys}.
    The template, when there is one, is what the next start takes; worldserver.conf is what runs now."""
    template, live = worldserver_template(conf_dir), worldserver_conf(conf_dir)
    def missing(path):
        if not path or not os.path.exists(path):
            return [key for key, _ in PLAYERS_CHAT]
        values = _log_values(path)
        return [key for key, _ in PLAYERS_CHAT if not _log_line_ok(key, values.get(key))]
    now = missing(live)
    later = missing(template) if template and os.path.exists(template) else now
    return {"recorded": not now, "next": not later, "missing": sorted(set(now) | set(later))}


def enable_logs(conf_dir, backup_dir, lines=None):
    """Write the missing journal lines into worldserver.conf, and into its template when the server
    rebuilds worldserver.conf from one at every start. Returns (changed keys, backed-up file names).
    `lines` limits it to some of LOG_LINES (BG_STATISTICS, say)."""
    targets = [path for path in (worldserver_template(conf_dir), worldserver_conf(conf_dir))
               if path and os.path.exists(path)]
    if not targets:
        raise FileNotFoundError("%s not found next to %s" % (WORLDSERVER, conf_dir))
    # Decided from what the running worldserver.conf holds, never from the folder's name (a server built by hand may
    # have a CoA-Bots folder and a template too, 09/12): a line it already has was written by whatever starts the server
    # (CoA Bots' start writes the bots' loggers into its copy at every start, in place), so the template does not get it.
    # A line it lacks is written in both: the start that rebuilds the file sets an existing key in place, never twice.
    template, live = worldserver_template(conf_dir), worldserver_conf(conf_dir)
    running = _log_values(live) if os.path.exists(live) else {}
    changed = []
    for path in targets:
        wanted = [(key, value) for key, value in (lines or LOG_LINES)
                  if not (path == template and _log_line_ok(key, running.get(key)))]
        for key in (_write_log_lines(path, backup_dir, wanted) if wanted else []):
            if key not in changed:
                changed.append(key)
    return changed, ", ".join(os.path.basename(path) for path in targets) if changed else None


def _write_log_lines(path, backup_dir, lines=None):
    """Set the journal lines missing from one file, after a backup of it. Returns the keys written."""
    found = _log_values(path)
    wanted = [(key, value) for key, value in (lines or LOG_LINES) if not _log_line_ok(key, found.get(key))]
    if not wanted:
        return []
    raw = open(path, "rb").read()
    text = raw.decode("utf-8", errors="replace")
    newline = "\r\n" if "\r\n" in text else "\n"
    lines = text.split(newline)
    left = dict(wanted)
    for i, line in enumerate(lines):
        m = re.match(r"^(\s*)([A-Za-z0-9_.]+)(\s*=\s*)", line)
        if m and m.group(2) in left:
            lines[i] = "%s = %s" % (m.group(2), left.pop(m.group(2)))
    if left:
        while lines and lines[-1] == "":
            lines.pop()
        lines += ["", "#", "#    Journals read by the SquidBots dashboard (chat, loot, spells, battlegrounds), added by the dashboard.", "#", ""]
        lines += ["%s = %s" % (key, value) for key, value in wanted if key in left] + [""]
    os.makedirs(backup_dir, exist_ok=True)
    backup = os.path.join(backup_dir, "%s.%s.bak" % (os.path.basename(path),
                                                       datetime.datetime.now().strftime("%Y-%m-%d_%H%M%S")))
    shutil.copy2(path, backup)
    temporary = path + ".tmp"
    with open(temporary, "wb") as handle:
        handle.write(newline.join(lines).encode("utf-8"))
    os.replace(temporary, path)
    return [key for key, _ in wanted]
