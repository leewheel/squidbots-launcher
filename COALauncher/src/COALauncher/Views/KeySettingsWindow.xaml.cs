using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Input;
using COALauncher.Services;
using COALauncher.Services.Assistant;

namespace COALauncher.Views;

/// <summary>键位设置窗口入参。</summary>
public sealed class KeySettingsContext
{
    public string ClassCn = "";
    public string ClassToken = "";
    public int ClassIndex;
    public string CycleName = "";
    public string CyclePath = "";
    public string DataDir = "";
    public string ClientDir = "";
    public Keyset Keyset;
    public Dictionary<string, List<int>> Names = new();
    public LauncherSettings Cfg;
    public Action SaveCfg;
    public Func<string, string, string, string> Prompt;
    public Action<HashSet<int>> OnDisabledChanged;
    public Action<string> Log;
    /// <summary>"我的循环" / "内置脚本" 等来源说明（仅展示用）。</summary>
    public string OriginLabel = "";
}

//By leewheel 20261230 键位设置窗口（对齐原版 COA小助手_v1.0.0 gui/coa_qt.py do_show_keys）：
//  8 列表格 启用/#/技能·动作/类型/实际键位/期望键位/公共GCD/条件说明（中文），
//  勾选/取消勾选即启用/禁用该步骤（立即生效，写入 assistant\cycle_disabled.json），
//  顶部可绑本循环单发/连发触发键（存 LauncherSettings.AssistantCycleKeys）。
public partial class KeySettingsWindow : Window
{
    public sealed class KeyRow : INotifyPropertyChanged
    {
        private readonly KeySettingsWindow _win;
        public KeyRow(KeySettingsWindow win) { _win = win; }

        public CycleStep Step { get; init; }
        public int Num => Step?.Num ?? 0;
        public int Index { get; init; }
        public string Skill => Step?.Skill ?? "";
        public string Kind { get; init; } = "-";
        public string Extra { get; init; } = "";
        public string ActualKey { get; init; } = "（未映射）";
        public string NoGcdText { get; init; } = "有";
        public string Desc { get; init; } = "";

        private string _wantKey = "-";
        public string WantKey
        {
            get => _wantKey;
            set { if (_wantKey == value) return; _wantKey = value ?? "-"; OnPropertyChanged(nameof(WantKey)); }
        }

        private bool _enabled = true;
        public bool Enabled
        {
            get => _enabled;
            set
            {
                if (_enabled == value) return;
                _enabled = value;
                OnPropertyChanged(nameof(Enabled));
                _win?.OnRowEnabledChanged(this);
            }
        }

        /// <summary>不触发回调地设置启用态（批量操作/初始化用）。</summary>
        public void SetEnabledSilent(bool on)
        {
            if (_enabled == on) return;
            _enabled = on;
            OnPropertyChanged(nameof(Enabled));
        }

        public event PropertyChangedEventHandler PropertyChanged;
        private void OnPropertyChanged(string n) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(n));
    }

    private readonly KeySettingsContext _c;
    private readonly ObservableCollection<KeyRow> _rows = new();
    private HashSet<int> _disabled = new();
    private bool _loading;
    private string _keydataPath = "";

    public KeySettingsWindow(Window owner, KeySettingsContext ctx)
    {
        InitializeComponent();
        if (owner != null) { Owner = owner; WindowStartupLocation = WindowStartupLocation.CenterOwner; }
        _c = ctx ?? throw new ArgumentNullException(nameof(ctx));

        Title = "键位设置 · " + (_c.CycleName ?? "");
        TxtCycle.Text = "循环：" + (_c.CycleName ?? "");
        GridKeys.ItemsSource = _rows;

        _keydataPath = Path.Combine(_c.DataDir ?? "", "Interface", "AddOns", "CoAAssistant", "CoAKeyData.lua");
        TxtSub.Text = "键位来源：内置键位表（keyset_coa.json）" +
                      (string.IsNullOrEmpty(_c.OriginLabel) ? "" : "  ｜  " + _c.OriginLabel);

        // 顶部触发键
        var ck = $"{_c.ClassToken}/{_c.CycleName}";
        CycleKeyPair pair = null;
        _c.Cfg?.AssistantCycleKeys?.TryGetValue(ck, out pair);
        TxtTrigSingle.Text = pair?.Single ?? "";
        TxtTrigBurst.Text = pair?.Burst ?? "";

        _disabled = CycleControl.Get(_c.DataDir, _c.ClassToken, _c.CycleName);
        BuildRows();
    }

    private void BuildRows()
    {
        _loading = true;
        _rows.Clear();
        try
        {
            var cycle = Cycle.FromIni(_c.CyclePath);
            var stepsMap = new Dictionary<string, JsonStepInfo>();
            if (_c.Keyset != null && _c.Keyset.Classes.TryGetValue(_c.ClassToken, out var ci))
                stepsMap = StepInfoMap.FromJson(ci);
            var desired = KeyDataLua.ReadDesired(_keydataPath, _c.ClassIndex);

            int idx = 0;
            foreach (var st in cycle.Steps)
            {
                idx++;
                var skill = st.Skill ?? "";
                string kind = "", extra = "";
                string actual = "（未映射）";
                if (stepsMap.TryGetValue(skill, out var rawInfo))
                {
                    var info = StepResolver.Resolve(cycle, rawInfo, skill);
                    kind = info?.Kind ?? "";
                    if (kind == "macro")
                        extra = !string.IsNullOrEmpty(info?.MacroName) ? info.MacroName : MacroNameOf(skill);
                    else
                        extra = !string.IsNullOrEmpty(info?.MacroName) ? info.MacroName : skill;
                    actual = string.IsNullOrEmpty(info?.Key) ? "（未映射）" : info.Key;
                }
                else if (skill.StartsWith("(宏)"))
                {
                    kind = "macro";
                    extra = MacroNameOf(skill);
                }
                else if (!skill.StartsWith("{") && !skill.StartsWith("$"))
                {
                    kind = "spell";
                    extra = skill;
                }

                string want = "-";
                if (kind == "macro" || kind == "spell")
                {
                    if (!string.IsNullOrEmpty(extra) && desired.TryGetValue((kind, extra), out var wk))
                        want = wk;
                    else if (actual != "（未映射）")
                        want = actual;
                }

                bool noGcd = (st.Expr ?? "").TrimStart().StartsWith("*");
                string desc;
                try { desc = ConditionText.Describe(st.Expr, cycle.Idmap, _c.Names); }
                catch { desc = st.Expr ?? ""; }

                var row = new KeyRow(this)
                {
                    Step = st,
                    Index = idx,
                    Kind = string.IsNullOrEmpty(kind) ? "-" : kind,
                    Extra = extra,
                    ActualKey = actual,
                    NoGcdText = noGcd ? "无" : "有",
                    Desc = desc,
                };
                row.WantKey = want;
                row.SetEnabledSilent(!_disabled.Contains(st.Num));
                _rows.Add(row);
            }
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, "解析循环失败：" + ex.Message, "提示", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        _loading = false;
        if (_rows.Count > 0) GridKeys.SelectedIndex = 0;
        TxtStatus.Text = _disabled.Count > 0 ? $"当前禁用 {_disabled.Count} 步" : "";
    }

    private static string MacroNameOf(string skill)
    {
        var s = (skill ?? "").Trim();
        return s.StartsWith("(宏)") ? s.Substring(3).Trim() : s;
    }

    // ==================== 启用/禁用 ====================
    private void OnRowEnabledChanged(KeyRow row)
    {
        if (_loading || row == null) return;
        if (row.Enabled) _disabled.Remove(row.Num);
        else _disabled.Add(row.Num);
        PersistDisabled();
    }

    private void PersistDisabled()
    {
        var ok = CycleControl.Set(_c.DataDir, _c.ClassToken, _c.CycleName, _disabled);
        _c.OnDisabledChanged?.Invoke(new HashSet<int>(_disabled));
        _c.Log?.Invoke($"已保存技能勾选：{_c.ClassToken} / {_c.CycleName} 禁用 {_disabled.Count} 步");
        TxtStatus.Text = ok
            ? (_disabled.Count > 0 ? $"已保存：禁用 {_disabled.Count} 步（立即生效）" : "已保存：全部启用")
            : "保存勾选失败（写入 cycle_disabled.json 出错）";
    }

    private void ApplyDisabled(IEnumerable<int> nums)
    {
        _disabled = new HashSet<int>(nums ?? Enumerable.Empty<int>());
        _loading = true;
        foreach (var r in _rows) r.SetEnabledSilent(!_disabled.Contains(r.Num));
        _loading = false;
        PersistDisabled();
    }

    private void OnAllOn(object sender, RoutedEventArgs e) => ApplyDisabled(Array.Empty<int>());

    private void OnAllOff(object sender, RoutedEventArgs e)
        => ApplyDisabled(_rows.Where(r => r.Step != null).Select(r => r.Num));

    // ==================== 触发键 ====================
    private void OnSaveTrigger(object sender, RoutedEventArgs e)
    {
        var sg = (TxtTrigSingle.Text ?? "").Trim().ToUpperInvariant();
        var bg = (TxtTrigBurst.Text ?? "").Trim().ToUpperInvariant();
        var bad = new List<string>();

        foreach (var (nm, val) in new[] { ("单发键", sg), ("连发键", bg) })
            if (val.Length > 0 && !HotkeyUtil.IsValid(val, allowSingle: true))
                bad.Add($"{nm}={val}");
        if (bad.Count > 0)
        {
            MessageBox.Show(this, "无法解析：" + string.Join("，", bad) + "\n示例：F9 / CTRL-F9", "热键格式有误",
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        var globals = HotkeyUtil.GlobalCombos(_c.Cfg);
        foreach (var (nm, val) in new[] { ("单发键", sg), ("连发键", bg) })
            if (val.Length > 0 && globals.Contains(val)) bad.Add($"{nm}={val}（与全局热键重复）");

        var ck = $"{_c.ClassToken}/{_c.CycleName}";
        foreach (var kv in _c.Cfg?.AssistantCycleKeys ?? new Dictionary<string, CycleKeyPair>())
        {
            if (string.Equals(kv.Key, ck, StringComparison.OrdinalIgnoreCase) || kv.Value == null) continue;
            var ovals = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                (kv.Value.Single ?? "").Trim().ToUpperInvariant(),
                (kv.Value.Burst ?? "").Trim().ToUpperInvariant(),
            };
            foreach (var (nm, val) in new[] { ("单发键", sg), ("连发键", bg) })
                if (val.Length > 0 && ovals.Contains(val)) bad.Add($"{nm}={val}（已被循环 {kv.Key} 使用）");
        }
        if (bad.Count > 0)
        {
            MessageBox.Show(this,
                "以下循环触发键不可用：\n" + string.Join("\n", bad) +
                "\n\n循环触发键不能与全局热键或其它循环重复，请更换后再保存。",
                "热键冲突", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        try
        {
            if (_c.Cfg != null)
            {
                _c.Cfg.AssistantCycleKeys ??= new Dictionary<string, CycleKeyPair>();
                // 去掉大小写不一致的旧键
                foreach (var k in _c.Cfg.AssistantCycleKeys.Keys
                             .Where(k => string.Equals(k, ck, StringComparison.OrdinalIgnoreCase)).ToList())
                    _c.Cfg.AssistantCycleKeys.Remove(k);
                if (sg.Length > 0 || bg.Length > 0)
                    _c.Cfg.AssistantCycleKeys[ck] = new CycleKeyPair { Single = sg, Burst = bg };
            }
            _c.SaveCfg?.Invoke();
            _c.Log?.Invoke($"已设置循环触发键：{_c.ClassToken}/{_c.CycleName} 单发={(sg.Length > 0 ? sg : "-")} 连发={(bg.Length > 0 ? bg : "-")}");
            TxtTrigSingle.Text = sg;
            TxtTrigBurst.Text = bg;
            TxtStatus.Text = "触发键已保存";
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, "保存失败：" + ex.Message, "提示", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    // ==================== 修改期望键位 ====================
    private void OnGridDoubleClick(object sender, MouseButtonEventArgs e) => ChangeKey();

    private void OnChangeKey(object sender, RoutedEventArgs e) => ChangeKey();

    private void ChangeKey()
    {
        int r = GridKeys.SelectedIndex;
        if (r < 0 || r >= _rows.Count)
        {
            MessageBox.Show(this, "请先选择一行。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        var row = _rows[r];
        if ((row.Kind != "macro" && row.Kind != "spell") || string.IsNullOrEmpty(row.Extra))
        {
            MessageBox.Show(this, "该步骤没有可修改的键位。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        if (!File.Exists(_keydataPath))
        {
            MessageBox.Show(this, "找不到键位表文件：\n" + _keydataPath + "\n（请先在工作台设置页「部署插件」）",
                "提示", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        var old = (string.IsNullOrEmpty(row.WantKey) || row.WantKey == "-") ? "ALT-X" : row.WantKey;
        var label = $"为 {row.Skill}（{row.Extra}）设置期望键位。\n" +
                    "请使用单修饰键组合：ALT-/CTRL-/SHIFT- + A-Z 0-9 F1-F12。\n" +
                    "如该键已被你占用，插件会顺延到下一个空闲键；游戏内 /reload 生效。";
        string nk;
        try { nk = _c.Prompt?.Invoke("修改键位", label, old); }
        catch { nk = null; }
        if (nk == null) return;
        nk = nk.Trim().ToUpperInvariant();
        if (!HotkeyUtil.IsValid(nk, allowSingle: false))
        {
            MessageBox.Show(this, "请使用单修饰键组合：ALT-/CTRL-/SHIFT- + A-Z 0-9 F1-F12（不能 ALT-F4，且只支持单修饰键）。",
                "无效键位", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        if (!KeyDataLua.WriteDesired(_keydataPath, _c.ClassIndex, row.Kind, row.Extra, nk, out var err))
        {
            MessageBox.Show(this, "修改失败：" + err + "\n（该步骤尚未登记到键位表时，需先做键位同步/自动匹配）",
                "提示", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        // 客户端已部署插件时一并同步过去（/reload 生效）
        try
        {
            if (!string.IsNullOrEmpty(_c.ClientDir))
            {
                var dst = Path.Combine(_c.ClientDir, "Interface", "AddOns", "CoAAssistant", "CoAKeyData.lua");
                if (File.Exists(dst))
                {
                    File.Copy(_keydataPath, dst, overwrite: true);
                    _c.Log?.Invoke("已同步 CoAKeyData.lua 到客户端插件目录（游戏内 /reload 生效）");
                }
            }
        }
        catch (Exception ex) { _c.Log?.Invoke("同步 CoAKeyData.lua 失败：" + ex.Message); }

        row.WantKey = nk;
        _c.Log?.Invoke($"已修改期望键位：{row.Skill}（{row.Extra}）{old} -> {nk}（游戏内 /reload 生效）");
        TxtStatus.Text = $"已修改期望键位：{row.Skill} → {nk}（游戏内 /reload 生效）";
    }

    // ==================== 其他 ====================
    private void OnCopyMap(object sender, RoutedEventArgs e)
    {
        try
        {
            var lines = _rows.Select(r => string.Join("\t",
                r.Enabled ? "✓" : "", r.Index.ToString(), r.Skill, r.Kind, r.ActualKey, r.WantKey, r.NoGcdText, r.Desc));
            Clipboard.SetText(string.Join("\n", lines));
            TxtStatus.Text = $"已复制键位表（{_rows.Count} 行）到剪贴板";
        }
        catch (Exception ex)
        {
            TxtStatus.Text = "复制失败：" + ex.Message;
        }
    }

    private void OnClose(object sender, RoutedEventArgs e) => Close();
}
