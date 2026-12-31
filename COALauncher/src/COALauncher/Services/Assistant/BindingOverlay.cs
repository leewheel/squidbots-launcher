using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace COALauncher.Services.Assistant;

/// <summary>
/// By leewheel 20261231 实际键位覆盖（对齐原版 load_binding_overlay / apply_bind_overlay 的核心路径）：
/// 解析客户端 WTF\Account\&lt;账号&gt;\bindings-cache.wtf 里玩家游戏内的真实绑定（插件 SaveBindings 落盘），
/// 运行时覆盖 keyset 静态键位 —— 玩家改键 /reload 后助手立刻跟着按新键，不再发旧键。
///
/// 裁剪说明：原版还读插件 SavedVariables 的动作条映射与失败记录、按角色职业识别账号；
/// 本版先做 bindings-cache.wtf 直接绑定（改键即时生效的主路径），多账号取最近修改的存档。
/// </summary>
public sealed class BindingOverlay
{
    public readonly Dictionary<string, string> Spell = new(StringComparer.OrdinalIgnoreCase);
    public readonly Dictionary<string, string> Macro = new(StringComparer.OrdinalIgnoreCase);
    public string FilePath = "";
    public List<string> UnsafeSkipped { get; } = new();

    public int Total => Spell.Count + Macro.Count;

    /// <summary>扫描 bindings-cache.wtf：优先取最近修改的账号（多账号客户端也尽量拿当前在玩的）。</summary>
    public static BindingOverlay Load(string clientDir)
    {
        var ov = new BindingOverlay();
        try
        {
            if (string.IsNullOrWhiteSpace(clientDir) || !Directory.Exists(clientDir)) return ov;
            var accDir = Path.Combine(clientDir, "WTF", "Account");
            if (!Directory.Exists(accDir)) return ov;
            string latest = null;
            var latestTime = DateTime.MinValue;
            foreach (var f in Directory.EnumerateFiles(accDir, "bindings-cache.wtf", SearchOption.AllDirectories))
            {
                try
                {
                    var t = File.GetLastWriteTime(f);
                    if (t > latestTime) { latestTime = t; latest = f; }
                }
                catch { }
            }
            if (latest == null) return ov;
            ov.FilePath = latest;
            ov.Parse(File.ReadAllBytes(latest));
        }
        catch { /* 读不到就用静态键位，不影响启动 */ }
        return ov;
    }

    /// <summary>bindings-cache.wtf 是 UTF-8（老客户端偶有本地编码），按原版 _sync_decode_text 的回退顺序解。</summary>
    private void Parse(byte[] raw)
    {
        string text;
        try { text = new UTF8Encoding(false, true).GetString(raw); }
        catch
        {
            try { text = Encoding.GetEncoding(936).GetString(raw); }
            catch { return; }
        }
        foreach (var rawLine in text.Split('\n'))
        {
            var line = rawLine.Trim();
            if (!line.StartsWith("bind ", StringComparison.OrdinalIgnoreCase)) continue;
            var parts = line.Split(' ', 3);
            if (parts.Length < 3) continue;
            var key = parts[1].Trim().ToUpperInvariant();
            if (key.Length == 0) continue;
            var action = parts[2].Trim();
            if (action.StartsWith("SPELL ", StringComparison.OrdinalIgnoreCase))
            {
                var name = action[6..].Trim();
                if (name.Length > 0) Spell.TryAdd(name, key);
            }
            else if (action.StartsWith("MACRO ", StringComparison.OrdinalIgnoreCase))
            {
                var name = action[6..].Trim();
                if (name.Length > 0) Macro.TryAdd(name, key);
            }
        }
    }

    /// <summary>查某步骤的实际绑定键。spell 条目用技能名；macro 条目用宏名。命中返回 true。</summary>
    public bool TryGetKey(string kind, string skillName, string macroName, out string key)
    {
        key = "";
        if (Total == 0) return false;
        var isMacro = string.Equals(kind, "macro", StringComparison.OrdinalIgnoreCase);
        var table = isMacro ? Macro : Spell;
        var name = (isMacro ? macroName : skillName) ?? "";
        if (name.Length == 0 || !table.TryGetValue(name, out var k)) return false;
        k = (k ?? "").Trim().ToUpperInvariant();
        if (k.Length == 0) return false;
        // 以 W/A/S/D/Q/E 为基础键的绑定不采用（对齐原版：保留 keyset 安全键位，防止按出移动键）
        if (AssistantRunner.IsUnsafeCombo(k))
        {
            if (!string.IsNullOrEmpty(name)) UnsafeSkipped.Add(name + "=" + k);
            return false;
        }
        key = k;
        return true;
    }
}
