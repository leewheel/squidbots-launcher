using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace COALauncher.Services;

public sealed class ClockState
{
    public bool Configured { get; set; }
    public int Mode { get; set; }       // 0 跟随本地，1 固定时刻
    public int Hour { get; set; }
    public int Minute { get; set; }
    public string Source { get; set; } = "default";
    public string Text => Mode == 1 ? $"每天固定 {Hour:00}:{Minute:00}" : "跟随电脑本地时间";
}

//By leewheel 20261224 游戏内时间（CoA.Clock.*）：
//  主服写 configs\modules\coa.conf（带 .bak 备份）；国度写 settings.json（layer2 own 差异），重启该国度生成 configs 时保留不被抹掉
public sealed class ClockService
{
    private readonly AppPaths _paths;
    private readonly AppLog _log;
    public Func<ServerConfigService> ConfigResolver { get; set; }

    public ClockService(AppPaths paths, AppLog log)
    {
        _paths = paths;
        _log = log;
    }

    public string MainConfFile => Path.Combine(_paths.ServerDir ?? "", "configs", "modules", "coa.conf");

    public string ConfFileFor(string realmKey = "")
    {
        if (string.IsNullOrWhiteSpace(realmKey)) return MainConfFile;
        var cfg = ConfigResolver?.Invoke();
        if (cfg != null) return cfg.OwnFile(realmKey) + "（CoA.Clock.Mode/Hour/Minute）";
        return Path.Combine(_paths.ServerDir ?? "", "Royaumes", realmKey, "settings.json");
    }

    public ClockState Read(string realmKey = "")
    {
        var state = new ClockState { Mode = 0, Hour = 8, Minute = 0 };
        try
        {
            if (string.IsNullOrWhiteSpace(realmKey))
            {
                if (!File.Exists(MainConfFile)) { state.Configured = false; return state; }
                var text = File.ReadAllText(MainConfFile, Encoding.UTF8);
                state.Configured = true;
                state.Source = MainConfFile;
                state.Mode = ReadInt(text, "CoA.Clock.Mode", 0);
                state.Hour = Math.Clamp(ReadInt(text, "CoA.Clock.Hour", 8), 0, 23);
                state.Minute = Math.Clamp(ReadInt(text, "CoA.Clock.Minute", 0), 0, 59);
                return state;
            }

            // 国度：先看 layer2 settings.json 的 own，没有则看 layer1 主服 coa.conf
            var own = ConfigResolver?.Invoke()?.ReadOwn(realmKey);
            string mainText = File.Exists(MainConfFile) ? File.ReadAllText(MainConfFile, Encoding.UTF8) : "";
            state.Configured = !string.IsNullOrEmpty(mainText) || own != null;
            state.Source = "国度独立设置（存 settings.json，重启保留）";

            var mainMode = ReadInt(mainText, "CoA.Clock.Mode", 0);
            var mainHour = Math.Clamp(ReadInt(mainText, "CoA.Clock.Hour", 8), 0, 23);
            var mainMin = Math.Clamp(ReadInt(mainText, "CoA.Clock.Minute", 0), 0, 59);
            if (own != null && own.TryGetValue("coa.conf", out var bag))
            {
                if (bag.TryGetValue("CoA.Clock.Mode", out var om)) state.Mode = ParseLeadingInt(UnquoteVal(om), mainMode);
                else state.Mode = mainMode;
                if (bag.TryGetValue("CoA.Clock.Hour", out var oh)) state.Hour = Math.Clamp(ParseLeadingInt(UnquoteVal(oh), mainHour), 0, 23);
                else state.Hour = mainHour;
                if (bag.TryGetValue("CoA.Clock.Minute", out var om2)) state.Minute = Math.Clamp(ParseLeadingInt(UnquoteVal(om2), mainMin), 0, 59);
                else state.Minute = mainMin;
            }
            else { state.Mode = mainMode; state.Hour = mainHour; state.Minute = mainMin; }
            return state;
        }
        catch (Exception ex)
        {
            _log.Warn("读取游戏内时间失败：" + ex.Message);
            state.Configured = false;
            return state;
        }
    }

    private static string UnquoteVal(string v)
    {
        var s = v ?? "";
        return s.Length >= 2 && s.StartsWith('"') && s.EndsWith('"') ? s[1..^1] : s;
    }

    private static int ParseLeadingInt(string text, int fallback) => int.TryParse(Regex.Match(text ?? "", "-?\\d+").Value, out var n) ? n : fallback;

    public ClockState Write(int mode, int hour, int minute, string realmKey = "")
    {
        mode = mode == 1 ? 1 : 0;
        hour = Math.Clamp(hour, 0, 23);
        minute = Math.Clamp(minute, 0, 59);

        if (string.IsNullOrWhiteSpace(realmKey))
        {
            if (!File.Exists(MainConfFile)) throw new InvalidOperationException("没找到主服的 configs\\modules\\coa.conf，请先确认服务端目录是否正确。");
            var text = File.ReadAllText(MainConfFile, Encoding.UTF8);
            try { File.Copy(MainConfFile, MainConfFile + ".bak-clock-" + DateTime.Now.ToString("yyyyMMdd-HHmmss"), true); } catch { }
            text = ServerConfigService.WriteValue(text, "CoA.Clock.Mode", mode.ToString(), "");
            text = ServerConfigService.WriteValue(text, "CoA.Clock.Hour", hour.ToString(), "");
            text = ServerConfigService.WriteValue(text, "CoA.Clock.Minute", minute.ToString(), "");
            var tmp = MainConfFile + ".coa-tmp";
            File.WriteAllText(tmp, text, new UTF8Encoding(false));
            File.Move(tmp, MainConfFile, true);
        }
        else
        {
            var cfg = ConfigResolver?.Invoke() ?? throw new InvalidOperationException("配置服务尚未初始化。");
            // 通过 SaveRealmValuesAsync 走 catalog 校验（quoted/int 规范存储）
            var changes = new List<(string File, string Key, string Value, string Kind, bool Reset)>
            {
                ("coa.conf", "CoA.Clock.Mode", mode.ToString(), "int", false),
                ("coa.conf", "CoA.Clock.Hour", hour.ToString(), "int", false),
                ("coa.conf", "CoA.Clock.Minute", minute.ToString(), "int", false),
            };
            // 若 CoA.Clock.* 不在 catalog（模块未进目录），兜底直接写 own
            try
            {
                //By leewheel 20261226 Task.Run 隔离同步等待：防止内层 await 捕获 UI 上下文造成死锁
                System.Threading.Tasks.Task.Run(() => cfg.SaveRealmValuesAsync(realmKey, changes)).GetAwaiter().GetResult();
            }
            catch
            {
                var own = cfg.ReadOwn(realmKey);
                if (!own.TryGetValue("coa.conf", out var bag)) own["coa.conf"] = bag = new Dictionary<string, string>();
                bag["CoA.Clock.Mode"] = mode.ToString();
                bag["CoA.Clock.Hour"] = hour.ToString();
                bag["CoA.Clock.Minute"] = minute.ToString();
                cfg.WriteOwn(realmKey, own);
            }
        }
        return Read(realmKey);
    }

    private static int ReadInt(string text, string key, int fallback)
    {
        var m = Regex.Match(text ?? "", $@"^[ \t]*{Regex.Escape(key)}[ \t]*=[ \t]*""?(-?\d+)""?", RegexOptions.Multiline);
        return m.Success && int.TryParse(m.Groups[1].Value, out var v) ? v : fallback;
    }
}
//End By leewheel
