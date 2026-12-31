using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;

namespace COALauncher.Services.Assistant;

/// <summary>
/// 循环运行器：刷新 → 目标闸门 → 战斗闸门 → 读条/GCD → choose → send。
/// 与 Python cmd_run 同语义。作者：吃吃 QQ：445919061
/// </summary>
//By leewheel 20261229
public sealed class AssistantRunner : IDisposable
{
    // ---- Win32 ----
    [DllImport("user32.dll")] private static extern uint SendInput(uint n, In[] inputs, int size);
    [StructLayout(LayoutKind.Sequential)] private struct Ki { public ushort Vk; public ushort Scan; public uint Flags; public uint Time; public IntPtr Extra; }
    [StructLayout(LayoutKind.Sequential)] private struct Mi { public int Dx; public int Dy; public uint MouseData; public uint Flags; public uint Time; public IntPtr Extra; }
    [StructLayout(LayoutKind.Explicit)] private struct In { [FieldOffset(0)] public uint Type; [FieldOffset(8)] public Ki Ki; [FieldOffset(8)] public Mi Mi; }
    [DllImport("user32.dll")] private static extern IntPtr PostMessageW(IntPtr hwnd, uint msg, IntPtr wparam, IntPtr lparam);
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hwnd, out RECT r);
    [StructLayout(LayoutKind.Sequential)] private struct RECT { public int L, T, R, B; }
    private delegate bool EnumWindowsProc(IntPtr h, IntPtr lp);
    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowsProc cb, IntPtr lp);
    [DllImport("user32.dll")] private static extern ushort MapVirtualKeyW(uint vk, uint map);
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int vk);

    private static readonly HashSet<string> UnsafeBase = new() { "W", "A", "S", "D", "Q", "E" };
    private static readonly HashSet<string> ModVks = new() { "0x11", "0x12", "0x10", "0x5B", "0x5C" };
    private static readonly Dictionary<string, ushort> VkTable = new() { ["ALT"] = 0x12, ["CTRL"] = 0x11, ["CONTROL"] = 0x11, ["SHIFT"] = 0x10 };
    private static readonly Dictionary<string, ushort> KeyVk = new() { ["TAB"] = 0x09, ["SPACE"] = 0x20, ["ENTER"] = 0x0D, ["ESC"] = 0x1B, ["BACKSPACE"] = 0x08 };

    static AssistantRunner()
    {
        foreach (var c in "ABCDEFGHIJKLMNOPQRSTUVWXYZ") KeyVk[c.ToString()] = c;
        foreach (var d in "0123456789") KeyVk[d.ToString()] = d;
        for (int i = 1; i <= 12; i++) KeyVk["F" + i] = (ushort)(0x70 + i - 1);
    }

    // ---- 配置 ----
    public double IntervalSec = 0.1;
    public double HoldMs = 60;
    public double GcdQueue = 0.30;
    public bool NoGcdWait;
    public bool StopOutOfCombat;
    public bool Background;
    public bool NoFocusCheck;
    /// <summary>By leewheel 20261230 单发模式：只按 RequestSingleStep 放一步（连发键关掉时用）。</summary>
    public bool SingleStepMode;

    /// <summary>By leewheel 20261231 玩家实际键位覆盖（bindings-cache.wtf）；启动循环/改键后随时可整体替换。</summary>
    public BindingOverlay KeyOverlay;

    private readonly AssistantEngine.GameParams _gp;
    private readonly Cycle _cycle;
    private readonly Keyset _keyset;
    private readonly Dictionary<string, List<int>> _names;
    //By leewheel 20261230 改为可整体替换的快照引用：键位设置窗口勾选后立即生效（不重启循环）
    private volatile HashSet<int> _disabled;
    private readonly string _classToken;
    private readonly Action<string> _log;
    private Thread _thread;
    private volatile bool _running;

    public bool Running => _running;
    public event Action<string, string> ActionFired;   // (skill, key)
    /// <summary>By leewheel 20261231 自动停止通知（脱战/GameParams 丢失），VM 收到后复位状态栏与按钮。</summary>
    public event Action<string>? AutoStopped;

    public AssistantRunner(AssistantEngine.GameParams gp, Cycle cycle, Keyset keyset,
        Dictionary<string, List<int>> names, HashSet<int> disabled, string classToken, Action<string> log)
    {
        _gp = gp; _cycle = cycle; _keyset = keyset; _names = names; _disabled = disabled ?? new();
        _classToken = classToken; _log = log ?? (_ => { });
    }


    /// <summary>By leewheel 20261230 替换禁用步骤集合（键位设置窗口勾选即时生效）。</summary>
    public void SetDisabled(HashSet<int> disabled) => _disabled = disabled ?? new HashSet<int>();

    /// <summary>By leewheel 20261230 插入暂停：暂停热键按下的 N 秒内不施法，过后自动继续（对齐原版 do_insert_pause）。</summary>
    private long _pauseUntilTicks;
    public void PauseSeconds(double seconds)
    {
        var t = DateTime.UtcNow.AddSeconds(Math.Max(0.5, seconds)).Ticks;
        Interlocked.Exchange(ref _pauseUntilTicks, t);
    }

    private CancellationTokenSource _cts = new();

    /// <summary>
    /// By leewheel 20261230 单发模式（对齐原版 single 热键 / do_step）：置位后循环只放一个技能就回到待机。
    /// 与连发的区别是「放一步就停」，所以 _running 保持 true（线程还活着），由 StepPending 消费一次。
    /// </summary>
    private int _stepPending;
    public void RequestSingleStep() => Interlocked.Exchange(ref _stepPending, 1);
    /// <summary>是否处于单发待触发状态（UI 用来判断按钮可用性）。</summary>
    public bool StepPending => Volatile.Read(ref _stepPending) != 0;

    public void Start()
    {
        if (_thread != null && _thread.IsAlive) return;
        _cts.Dispose();
        _cts = new CancellationTokenSource();
        _running = true;
        _thread = new Thread(() => Loop(_cts.Token)) { IsBackground = true, Name = "CoAAssistant-Runner" };
        _thread.Start();
    }

    public void Stop()
    {
        _running = false;
        _cts.Cancel();
    }

    private void Loop(CancellationToken ct)
    {
        var tracker = new CombatTracker(StopOutOfCombat);
        bool oocWait = false;
        double lastPressAt = 0;
        (string Skill, string Key)? lastAction = null;
        (int, int, double, int)? lastTKey = null;
        IntPtr hwnd = 0;
        if (Background) hwnd = FindWowHwnd(_gp.Pid);

        while (!ct.IsCancellationRequested)
        {
            try
            {
                //By leewheel 20261231 对齐原版 _handle_game_lost：GameParams 不可用（读条/reload/角色选择/游戏退出）
                //  立即停止循环并通知 VM；此前只无限刷 "runner error" 日志，界面一直显示运行中
                try { _gp.Refresh(); }
                catch (Exception exGp)
                {
                    var gpMsg = "读取 GameParams 失败：" + exGp.Message + "，循环已自动停止；进入世界后请点「连接 / 探针」重新连接";
                    _log(gpMsg);
                    _running = false;
                    _cts.Cancel();
                    AutoStopped?.Invoke(gpMsg);
                    break;
                }
                if (!_running) { Thread.Sleep((int)(IntervalSec * 1000)); continue; }

                //By leewheel 20261230 暂停插入期间不施法
                if (DateTime.UtcNow.Ticks < Interlocked.Read(ref _pauseUntilTicks))
                {
                    Thread.Sleep((int)(IntervalSec * 1000));
                    continue;
                }

                // 焦点检查（仅前台模式）
                if (!Background && !NoFocusCheck)
                {
                    var h = GetForegroundWindow();
                    GetWindowThreadProcessId(h, out var fpid);
                    if ((int)fpid != _gp.Pid) { Thread.Sleep((int)(IntervalSec * 1000)); continue; }
                }

                //By leewheel 20261231 单发键请求在连跑模式下也消费：独立放一步后继续连跑
                //  （对齐原版 do_single_step；此前 RequestSingleStep 只在 SingleStepMode 有效，普通模式按了没反应）
                if (!SingleStepMode && StepPending)
                {
                    Interlocked.Exchange(ref _stepPending, 0);
                    try
                    {
                        var ev1 = new Evaluator(_gp, _cycle, _names, _keyset, _disabled, false, false, true, _log, KeyOverlay);
                        var r1 = ev1.Choose(_classToken);
                        if (r1.HasValue)
                        {
                            var (sk1, k1, _) = r1.Value;
                            if (IsUnsafeCombo(k1)) _log("WARN 拒绝发送不安全组合键 " + k1);
                            else
                            {
                                if (Background) SendComboBackground(k1, HoldMs, ref hwnd);
                                else SendCombo(k1, HoldMs);
                                ActionFired?.Invoke(sk1, k1);
                                _log("单发按键 " + k1 + " -> " + sk1);
                            }
                        }
                        else _log("单发：无可用步骤");
                    }
                    catch (Exception ex1) { _log("单发失败: " + ex1.Message); }
                    Thread.Sleep((int)(IntervalSec * 1000));
                    continue;
                }

                // 换目标：重置步骤锁存
                var tk = TargetKey();
                if (tk != lastTKey) { lastTKey = tk; lastAction = null; }

                // 战斗闸门
                var evc = tracker.Update(_gp);
                if (evc == "enter") { oocWait = false; _log("in combat (621=1) -> continue rotation"); }
                else if (evc == "leftover") _log("leftover combat flag cleared -> continue rotation");
                else if (evc == "stop")
                {
                    //By leewheel 20261231 对齐原版 7029：脱战自动停止用原版中文文案，并通知 VM 复位状态栏
                    //  （此前只改内部 _running，界面仍显示「运行中」）
                    var oocMsg = "检测到脱战（Param[0621]=0），自动停止循环；选中下一个目标后按连发键继续";
                    _log(oocMsg);
                    _running = false; lastAction = null;
                    AutoStopped?.Invoke(oocMsg);
                    Thread.Sleep((int)(IntervalSec * 1000)); continue;
                }
                if (StopOutOfCombat && tracker.PrevIn == false && !oocWait)
                {
                    oocWait = true;
                    _log("out of combat (621=0) with target -> full rotation (opens combat)");
                }

                // 目标闸门
                var gate = TargetGate();
                if (gate != "ok")
                {
                    if (lastAction?.Skill != "__no_target__") _log("no valid target (" + gate + ") -> wait");
                    lastAction = ("__no_target__", gate);
                    Thread.Sleep((int)(IntervalSec * 1000)); continue;
                }
                if (lastAction?.Skill == "__no_target__")
                {
                    lastAction = null;
                    _log("target acquired (" + _cycle.Name + ") -> start");
                }

                // 读条中不按新键
                if (CastingLeft() > 0.05) { Thread.Sleep(Math.Min((int)(IntervalSec * 1000), 50)); continue; }

                var now = DateTime.UtcNow;
                bool gcdReady = (NoGcdWait || GcdLeft() <= GcdQueue) && (lastPressAt == 0 || now.TimeOfDay.TotalSeconds - lastPressAt >= 0.55);
                var ev = new Evaluator(_gp, _cycle, _names, _keyset, _disabled, false, false, gcdReady, _log, KeyOverlay);
                //By leewheel 20261230 单发模式：没按下单发键就待机（连发照常跑）
                if (SingleStepMode && !StepPending) { Thread.Sleep((int)(IntervalSec * 1000)); continue; }

                var res = ev.Choose(_classToken);
                if (res.HasValue)
                {
                    var (skill, key, _) = res.Value;
                    if (IsUnsafeCombo(key))
                    {
                        _log("WARN 拒绝发送不安全组合键 " + key + "（基础键 W/A/S/D/Q/E；请脱战 /reload 重绑）");
                        Thread.Sleep((int)(IntervalSec * 1000)); continue;
                    }
                    if (lastAction == null || lastAction.Value.Skill != skill || lastAction.Value.Key != key)
                        _log("press " + key + " -> " + skill);
                    lastAction = (skill, key);
                    if (Background) SendComboBackground(key, HoldMs, ref hwnd);
                    else SendCombo(key, HoldMs);
                    if (ev.LastStep != null && !Evaluator.IsNoGcdStep(ev.LastStep)) lastPressAt = now.TimeOfDay.TotalSeconds;
                    ActionFired?.Invoke(skill, key);
                    //单发：放这一步就把待触发标志消费掉
                    if (SingleStepMode) Interlocked.Exchange(ref _stepPending, 0);
                    Thread.Sleep(Math.Max(80, (int)(HoldMs + 40)));
                    continue;
                }
                lastAction = null;
            }
            catch (Exception ex)
            {
                _log("runner error: " + ex.Message);
            }
            Thread.Sleep((int)(IntervalSec * 1000));
        }
        _running = false;
    }

    // ---- 闸门 ----
    private string TargetGate()
    {
        try { if ((int)_gp.Param(2011) == 0) return "none"; }
        catch { return "ok"; }
        try
        {
            if ((int)_gp.Param(2021) != 0 && !_cycle.AllowsFriendly) return "friendly";
        }
        catch { }
        try { if ((double)_gp.Param(2426) <= 0) return "dead"; }
        catch { }
        return "ok";
    }

    private (int, int, double, int)? TargetKey()
    {
        try
        {
            return ((int)_gp.Param(2333), (int)_gp.Param(2341), (double)_gp.Param(2544), (int)_gp.Param(2211));
        }
        catch { return null; }
    }

    private double CastingLeft()
    {
        try { if ((double)_gp.Param(833) > 0.5) return (double)_gp.Param(865); }
        catch { }
        return 0.0;
    }

    private double GcdLeft()
    {
        try { return (double)_gp.Param(4826); }
        catch { return 0.0; }
    }

    // ---- 发键 ----
    public static (List<ushort> Mods, ushort Vk) ParseCombo(string combo)
    {
        var mods = new List<ushort>();
        ushort vk = 0;
        foreach (var p in (combo ?? "").Split('-').Select(x => x.Trim().ToUpperInvariant()).Where(x => x.Length > 0))
        {
            if (VkTable.TryGetValue(p, out var m)) mods.Add(m);
            else if (KeyVk.TryGetValue(p, out var k)) vk = k;
            else if (p.Length == 1) vk = p[0];
        }
        return (mods, vk);
    }

    public static string ComboBaseKey(string combo)
    {
        var parts = (combo ?? "").Split('-').Select(x => x.Trim().ToUpperInvariant()).Where(x => x.Length > 0).ToList();
        return parts.Count > 0 ? parts[^1] : "";
    }

    public static bool IsUnsafeCombo(string combo) => UnsafeBase.Contains(ComboBaseKey(combo));

    private static void FillKeyInput(In inp, ushort vk, bool up)
    {
        inp.Type = 1;
        inp.Ki.Vk = vk;
        inp.Ki.Scan = MapVirtualKeyW(vk, 0);
        inp.Ki.Flags = up ? 0x0002u : 0u;
    }

    public static bool SendCombo(string combo, double holdMs)
    {
        if (IsUnsafeCombo(combo)) return false;
        var (mods, vk) = ParseCombo(combo);
        if (vk == 0) return false;
        var seq = new List<(ushort Key, bool Up)>();
        foreach (var m in mods) seq.Add((m, false));
        seq.Add((vk, false));
        seq.Add((vk, true));
        foreach (var m in mods.AsEnumerable().Reverse()) seq.Add((m, true));
        var arr = new In[seq.Count];
        for (int i = 0; i < seq.Count; i++) FillKeyInput(arr[i], seq[i].Key, seq[i].Up);
        var sent = SendInput((uint)seq.Count, arr, Marshal.SizeOf<In>());
        if (sent != seq.Count)
        {
            foreach (var m in mods.AsEnumerable().Reverse()) { var f = new In(); FillKeyInput(f, m, true); SendInput(1, new[] { f }, Marshal.SizeOf<In>()); }
            return false;
        }
        return true;
    }

    public void SendComboBackground(string combo, double holdMs, ref IntPtr hwnd)
    {
        if (IsUnsafeCombo(combo)) return;
        var (mods, vk) = ParseCombo(combo);
        if (vk == 0) return;
        if (hwnd == IntPtr.Zero) hwnd = FindWowHwnd(_gp.Pid);
        if (hwnd == IntPtr.Zero) return;
        foreach (var m in mods) PostMessageW(hwnd, 0x0100, m, new IntPtr(1));
        Thread.Sleep(5);
        PostMessageW(hwnd, 0x0100, vk, new IntPtr(1));
        Thread.Sleep((int)holdMs);
        PostMessageW(hwnd, 0x0101, vk, new IntPtr(unchecked((int)0xC0000001)));
        foreach (var m in mods.AsEnumerable().Reverse()) PostMessageW(hwnd, 0x0101, m, new IntPtr(unchecked((int)0xC0000001)));
    }

    public static IntPtr FindWowHwnd(int pid)
    {
        if (pid == 0) return IntPtr.Zero;
        var found = new List<(IntPtr Hwnd, long Area)>();
        bool Cb(IntPtr h, IntPtr lp)
        {
            GetWindowThreadProcessId(h, out var p);
            if ((int)p == pid && IsWindowVisible(h))
            {
                GetWindowRect(h, out var r);
                found.Add((h, (long)Math.Max(0, r.R - r.L) * Math.Max(0, r.B - r.T)));
            }
            return true;
        }
        EnumWindows(Cb, IntPtr.Zero);
        found.Sort((a, b) => b.Area.CompareTo(a.Area));
        return found.Count > 0 ? found[0].Hwnd : IntPtr.Zero;
    }

    public void Dispose() { Stop(); }

    /// <summary>战斗跟踪（与 Python CombatTracker 同语义）。</summary>
    private sealed class CombatTracker
    {
        private readonly bool _enabled;
        public bool? PrevIn;
        private bool _armed;
        private double? _enterSince;
        private double? _hpRef;

        public CombatTracker(bool enabled) { _enabled = enabled; }

        public string Update(AssistantEngine.GameParams gp)
        {
            if (!_enabled) return null;
            bool inCombat;
            double? hp = null;
            try
            {
                inCombat = (int)gp.Param(621) != 0;
                if ((int)gp.Param(2011) != 0 && (int)gp.Param(2021) == 0 && (double)gp.Param(2426) > 0)
                    hp = (double)gp.Param(2426);
            }
            catch { return null; }
            var now = DateTime.UtcNow.TimeOfDay.TotalSeconds;
            string ev = null;
            if (inCombat)
            {
                if (PrevIn == false)
                {
                    _armed = true; _enterSince = now; _hpRef = hp; ev = "enter";
                }
                else
                {
                    if (PrevIn == null)
                    {
                        _enterSince = now; _hpRef = hp;
                        if (hp != null && hp < 99.0) _armed = true;
                    }
                    else
                    {
                        if (_hpRef == null && hp != null) _hpRef = hp;
                        if (hp != null && _hpRef != null && hp < _hpRef - 0.5) _armed = true;
                        if (!_armed && _enterSince != null && now - _enterSince >= 10.0) _armed = true;
                    }
                }
            }
            else
            {
                if (PrevIn == true) ev = _armed ? "stop" : "leftover";
                PrevIn = false;
                return ev;
            }
            PrevIn = inCombat;
            return ev;
        }
    }
}