using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;

namespace COALauncher.Services.Assistant;

/// <summary>
/// By leewheel 20261230 全局热键守护（对齐原版 coa_qt.py _hotkey_loop 7102-7153）。
///
/// 为什么用轮询而不是 RegisterHotKey：原版是 GetAsyncKeyState 轮询 + 边沿检测，
/// 一是能拿到「按住」状态（连发模式 1 需要 down/up 两个边沿），二是不会跟游戏抢热键注册
/// （RegisterHotKey 是全局独占，注册失败就哑了，玩家还看不出为什么）。
///
/// 语义对齐原版：
///   mode 1 = 按住连发键连续施法（down 开始 / up 停止）
///   mode 2 = 按一次切换（按下沿翻转）
///   mode 3 = 按下沿开始，中止键停止
///   single = 按一次执行一步；stop = 中止；pause = 插入暂停；start = 切换
/// </summary>
public sealed class AssistantHotkeys : IDisposable
{
    private const int VK_CONTROL = 0x11;
    private const int VK_MENU = 0x12;      // ALT
    private const int VK_SHIFT = 0x10;
    private const int VK_WIN = 0x5B;

    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int vk);

    /// <summary>连发键按下沿/按住状态变化。</summary>
    public event Action? BurstDown;
    public event Action? BurstUp;
    /// <summary>连发/启动热键按下沿：切换运行。</summary>
    public event Action? Toggle;
    /// <summary>单发热键按下沿：执行一步。</summary>
    public event Action? Single;
    /// <summary>中止热键按下沿。</summary>
    public event Action? Stop;
    /// <summary>暂停热键按下沿。</summary>
    public event Action? InsertPause;

    private sealed class Slot
    {
        public string Combo = "";
        public ushort Vk;
        public uint Mods;
        public bool Was;
    }

    //By leewheel 20261231 暂停键补满 5 个（对齐原版 _pause_combos，此前只有 4 个）
    private readonly Slot[] _slots = new Slot[9];
    private readonly Thread _th;
    private volatile bool _alive = true;
    private int _mode = 2;
    private long _lastToggleDown;

    public AssistantHotkeys()
    {
        for (int i = 0; i < _slots.Length; i++) _slots[i] = new Slot();
        _th = new Thread(Loop) { IsBackground = true, Name = "CoaHotkeys" };
        _th.Start();
    }

    /// <summary>当前连发模式：1=按住连发 2=按下切换 3=按下开始/中止键停止。</summary>
    public int Mode
    {
        get => _mode;
        set => _mode = value < 1 || value > 3 ? 2 : value;
    }

    /// <summary>按下配置里的热键（空串表示不启用该键）。传 null 表示全部关闭。</summary>
    public void Apply(string? toggle, string? single, string? stop, string? start, string? pause, int mode)
    {
        Mode = mode;
        var combos = new[]
        {
            toggle,      // 0 连发
            start,       // 1 启动
            single,      // 2 单发
            stop,        // 3 中止
            FirstPause(pause),   // 4..8 暂停（对齐原版最多 5 个）
            SecondPause(pause),
            ThirdPause(pause),
            FourthPause(pause),
            FifthPause(pause),
        };
        for (int i = 0; i < _slots.Length; i++)
        {
            var (mods, vk) = AssistantRunner.ParseCombo(combos[i] ?? "");
            _slots[i].Combo = combos[i] ?? "";
            _slots[i].Vk = vk;
            _slots[i].Mods = 0;
            foreach (var m in mods) _slots[i].Mods |= VkToFlag(m);
            _slots[i].Was = false;
        }
    }

    private static uint VkToFlag(ushort vk) => vk switch
    {
        VK_CONTROL => 1u,
        VK_MENU => 2u,
        VK_SHIFT => 4u,
        VK_WIN => 8u,
        _ => 0u,
    };

    private static bool Down(int vk) => (GetAsyncKeyState(vk) & 0x8000) != 0;

    /// <summary>组合键当前是否按住（修饰键严格匹配：多了别的修饰键不算，对齐官方 _mods_exact）。
    ///  By leewheel 20261231 修复：此前只检查所需修饰键是否按下，ALT+F9 会误触发 F9、CTRL-Q 会误触发 Q。</summary>
    private static bool ComboDown(ushort vk, uint mods)
    {
        if (vk == 0) return false;
        if (!Down(vk)) return false;
        uint cur = 0;
        if (Down(VK_CONTROL)) cur |= 1u;
        if (Down(VK_MENU)) cur |= 2u;
        if (Down(VK_SHIFT)) cur |= 4u;
        if (Down(VK_WIN)) cur |= 8u;
        return cur == mods;
    }

    private void Loop()
    {
        while (_alive)
        {
            try { Tick(); }
            catch { /* 守护线程不许炸 */ }
            Thread.Sleep(50);
        }
    }

    private void Tick()
    {
        // 槽 0 = 连发键，按模式分派
        var s0 = _slots[0];
        bool down = ComboDown(s0.Vk, s0.Mods);
        bool edge = down && !s0.Was;
        s0.Was = down;

        if (edge)
        {
            //By leewheel 20261231 修复模式 1：按下沿要触发 BurstDown（此前 mode1 按下什么都不做，按住连发完全不可用）
            if (_mode == 1) { BurstDown?.Invoke(); _lastToggleDown = 1; }
            else if (_mode == 2) Toggle?.Invoke();
            else if (_mode == 3) BurstDown?.Invoke();
        }
        else if (_mode == 1 && !down)
        {
            // 按住连发：松手即停（原版 prev_down && !down -> burst_up）
            if (Interlocked.Exchange(ref _lastToggleDown, 0) == 1) BurstUp?.Invoke();
        }

        // 槽 1 = 启动热键（原版语义：等同切换）
        if (Edge(1)) Toggle?.Invoke();
        // 槽 2 = 单发
        if (Edge(2)) Single?.Invoke();
        // 槽 3 = 中止
        if (Edge(3)) Stop?.Invoke();
        // 槽 4..8 = 暂停
        for (int i = 4; i < _slots.Length; i++) if (Edge(i)) InsertPause?.Invoke();
    }

    private bool Edge(int i)
    {
        var s = _slots[i];
        bool down = ComboDown(s.Vk, s.Mods);
        bool edge = down && !s.Was;
        s.Was = down;
        return edge;
    }

    private static string? FirstPause(string? pause) => Part(pause, 0);
    private static string? SecondPause(string? pause) => Part(pause, 1);
    private static string? ThirdPause(string? pause) => Part(pause, 2);
    private static string? FourthPause(string? pause) => Part(pause, 3);
    private static string? FifthPause(string? pause) => Part(pause, 4);

    /// <summary>暂停键支持 ; | , ； 分隔，最多 5 个（对齐原版 _pause_combos）。</summary>
    private static string? Part(string? raw, int i)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var parts = raw.Split(new[] { ';', '|', ',', '；', '，' }, StringSplitOptions.RemoveEmptyEntries);
        var t = i < parts.Length ? parts[i].Trim() : "";
        return t.Length == 0 ? null : t.ToUpperInvariant();
    }

    public void Dispose()
    {
        _alive = false;
        try { _th.Join(300); } catch { }
    }
}