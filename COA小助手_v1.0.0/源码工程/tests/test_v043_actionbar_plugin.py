# -*- coding: utf-8 -*-
"""CoA 插件 CoAScanActionBars：动作条技能/宏与绑定键导出到 SavedVariables。"""
import io
import os
import lupa

HERE = os.path.dirname(os.path.abspath(__file__))
ADDON = os.path.join(os.path.dirname(HERE), "addon", "CoAAssistant")

rt = lupa.LuaRuntime(unpack_returned_tuples=True)
rt.execute(r'''
CoAAssistantDB = {}
function CreateFrame()
    return {
        RegisterEvent = function() end,
        SetScript = function() end,
    }
end
function GetSpellInfo(id) if id == 202 then return "碾压" end end
function GetActionInfo(slot)
    if slot == 1 then return "spell", 202, nil, 202 end
    if slot == 61 then return "macro", 1, nil, nil end
end
function GetBindingKey(cmd)
    if cmd == "ACTIONBUTTON1" then return "SHIFT-F9" end
    if cmd == "MULTIACTIONBAR1BUTTON1" then return "CTRL-F10" end
end
function GetMacroInfo(id)
    if id == 1 then return "COAM01", 1, "/cast 碾压" end
end
function GetMacroSpell(id)
    if id == 1 then return "碾压", "" end
end
''')
code = io.open(os.path.join(ADDON, "CoAKey.lua"), encoding="utf-8").read()
rt.execute(code)
rt.execute("CoAScanActionBars()")
res = rt.eval("{ spell = CoAAssistantDB.actionbar_binds['SHIFT-F9'], "
              "macro = CoAAssistantDB.actionbar_binds['CTRL-F10'], "
              "slots = CoAAssistantDB.actionbar_meta.slots }")
assert res["spell"] == "spell:碾压", res
assert "macro:COAM01" in res["macro"] and "spell:碾压" in res["macro"], res
assert res["slots"] == 2, res
print("CoA actionbar plugin export tests: OK", dict(res))
