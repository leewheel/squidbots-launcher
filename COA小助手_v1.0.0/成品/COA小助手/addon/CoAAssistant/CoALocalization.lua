------------------------------------------------------------
-- CoALocalization.lua
-- COA小助手客户端本地化文本
------------------------------------------------------------

COA_LOCALE = {
    ["title"] = "COA小助手",
    ["notes"] = "COA 技能循环采样与键位插件（配合桌面端使用）",
    ["boss"] = "BOSS",
    ["timer"] = "CoATimer",
    ["targetspell"] = "Target Spell Name for the longest spell name",
    ["Shield"] = "Shield",
    ["Beast"] = "Beast",
    ["Demon"] = "Demon",
    ["Dragonkin"] = "Dragonkin",
    ["Elemental"] = "Elemental",
    ["Giant"] = "Giant",
    ["Humanoid"] = "Humanoid",
    ["Mechanical"] = "Mechanical",
    ["Undead"] = "Undead",
}

if GetLocale() == "zhCN" then
    COA_LOCALE = {
        ["title"] = "COA小助手",
        ["notes"] = "COA 技能循环采样与键位插件（配合桌面端使用）",
        ["boss"] = "大招",
        ["timer"] = "COA定时器",
        ["targetspell"] = "目标技能最长的名字最长的名字",
        ["Shield"] = "盾牌",
        ["Beast"] = "野兽",
        ["Demon"] = "恶魔",
        ["Dragonkin"] = "龙类",
        ["Elemental"] = "元素生物",
        ["Giant"] = "巨人",
        ["Humanoid"] = "人型生物",
        ["Mechanical"] = "机械",
        ["Undead"] = "亡灵",
        ["OutOfRange"] = "超出范围",
        ["OutOfView"] = "目标不在视野中",
    }
end
