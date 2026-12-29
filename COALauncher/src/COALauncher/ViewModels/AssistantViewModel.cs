using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Input;
using COALauncher.Core;
using COALauncher.Services;
using COALauncher.Services.Assistant;

namespace COALauncher.ViewModels;

/// <summary>
/// COA小助手页（C# 内嵌版，取代「拉起独立 exe」方案）。
/// 引擎逻辑复刻自 COA小助手_v1.0.0 源码工程 engine/coa_engine.py（作者：吃吃 QQ：445919061）。
/// 数据随启动器发布（Assets\assistant → 输出目录 assistant\），不依赖第三方成品目录。
/// </summary>
//By leewheel 20261229
public sealed class AssistantViewModel : PageViewModel
{
    public AssistantViewModel(AppServices app, Ui ui, MainViewModel main) : base(app, ui)
    {
        ConnectCommand = new AsyncCommand(ConnectAsync);
        StartCommand = new AsyncCommand(StartAsync, () => CanStart);
        StopCommand = new RelayCommand(() => Stop());
        RefreshCyclesCommand = new AsyncCommand(RefreshCyclesAsync);
        OpenDataFolderCommand = new RelayCommand(() => Ui.OpenFolder(DataDir));
    }

    /// <summary>老大要求：界面上必须写清楚作者与 QQ。</summary>
    public string AuthorText => AssistantService.AuthorText;
    public string VersionText => "C# 内嵌版 v" + AssistantService.Version;

    // ---- 数据目录 ----
    public string DataDir => Path.Combine(App.Paths.AppDir, "assistant");

    // ---- 进程/连接 ----
    public ObservableCollection<GameProcItem> Processes { get; } = new();
    private GameProcItem _selectedProc;
    public GameProcItem SelectedProc
    {
        get => _selectedProc;
        set { if (Set(ref _selectedProc, value)) OnPropertyChanged(nameof(CanConnect)); }
    }

    public bool CanConnect => SelectedProc != null && _gp == null;
    public bool Connected => _gp != null;
    public string StatusText => _gp == null ? "未连接" : $"已连接 pid={_gp.Pid} base=0x{_gp.Base.ToInt64():X} stride={_gp.Stride}";

    // ---- 职业/循环 ----
    public ObservableCollection<ClassItem> Classes { get; } = new();
    private ClassItem _selectedClass;
    public ClassItem SelectedClass
    {
        get => _selectedClass;
        set
        {
            if (Set(ref _selectedClass, value))
            {
                RefreshCycles();
                OnPropertyChanged(nameof(CanStart));
            }
        }
    }

    public ObservableCollection<CycleItem> Cycles { get; } = new();
    private CycleItem _selectedCycle;
    public CycleItem SelectedCycle
    {
        get => _selectedCycle;
        set { if (Set(ref _selectedCycle, value)) OnPropertyChanged(nameof(CanStart)); }
    }

    // ---- 运行 ----
    public bool Running => _runner?.Running == true;
    private string _stateText = "未连接";
    public string StateText { get => _stateText; private set => Set(ref _stateText, value); }
    private string _stateDot = "stopped";
    public string StateDot { get => _stateDot; private set => Set(ref _stateDot, value); }

    public bool CanStart => Connected && SelectedCycle != null && !Running;

    private AssistantEngine.GameParams _gp;
    private Keyset _keyset;
    private AssistantRunner _runner;

    // ---- 命令 ----
    public ICommand ConnectCommand { get; }
    public ICommand StartCommand { get; }
    public ICommand StopCommand { get; }
    public ICommand RefreshCyclesCommand { get; }
    public ICommand OpenDataFolderCommand { get; }

    public sealed class GameProcItem
    {
        public int Pid { get; init; }
        public string Name { get; init; }
        public string Display => $"{Name}（PID {Pid}）";
    }

    public sealed class ClassItem
    {
        public string Token { get; init; }
        public string Cn { get; init; }
        public int Index { get; init; }
        public string Display => $"{Index:D2} {Cn}（{Token}）";
    }

    public sealed class CycleItem
    {
        public CycleInfo Info { get; init; }
        public string Display => $"{Info.Name}（{Info.Steps} 步）";
    }

    // ---- 实现 ----
    private async Task ConnectAsync()
    {
        await RunAsync("连接游戏进程", async () =>
        {
            var proc = SelectedProc;
            if (proc == null) { Ui.Toast("先选一个游戏进程", "warn"); return; }
            AssistantEngine.GameParams gp = null;
            await Task.Run(() =>
            {
                using var reader = new AssistantEngine.ProcReader(proc.Pid);
                gp = new AssistantEngine.GameParams(reader);
            });
            _gp = gp;
            LoadKeyset();
            StateText = "已连接，载入循环…";
            StateDot = "running";
            Ui.Toast("已连接 " + gp.Pid + "，GameParams 基址 0x" + gp.Base.ToInt64().ToString("X"));
            OnPropertyChanged(nameof(Connected));
            OnPropertyChanged(nameof(StatusText));
            OnPropertyChanged(nameof(CanConnect));
            await RefreshCyclesAsync();
        });
    }

    private void LoadKeyset()
    {
        try { _keyset = Keyset.Load(DataDir); }
        catch (Exception ex) { App.Log.Warn("keyset 载入失败：" + ex.Message); }
    }

    private async Task RefreshCyclesAsync()
    {
        await RunAsync("载入循环", () =>
        {
            Classes.Clear();
            Cycles.Clear();
            if (_keyset != null)
            {
                foreach (var (token, info) in _keyset.Classes.OrderBy(kv => kv.Value.TryGetProperty("index", out var ix) ? ix.GetInt32() : 99))
                {
                    Classes.Add(new ClassItem
                    {
                        Token = token,
                        Cn = info.TryGetProperty("cn", out var cn) ? cn.GetString() : token,
                        Index = info.TryGetProperty("index", out var ix) ? ix.GetInt32() : 0,
                    });
                }
            }
            RefreshCycles();
            return Task.CompletedTask;
        });
    }

    private void RefreshCycles()
    {
        Cycles.Clear();
        if (_keyset == null || SelectedClass == null) return;
        foreach (var c in _keyset.Cycles.Where(c => c.Class == SelectedClass.Token))
            Cycles.Add(new CycleItem { Info = c });
    }

    private async Task StartAsync()
    {
        await RunAsync("启动循环", () =>
        {
            if (_gp == null || SelectedCycle == null) return Task.CompletedTask;
            var path = _keyset?.FindCycleFile(DataDir, SelectedCycle.Info);
            if (path == null || !File.Exists(path))
            {
                Ui.Error("循环文件缺失", SelectedCycle.Info.File + "（在 " + DataDir + " 下找不到）");
                return Task.CompletedTask;
            }
            var cycle = Cycle.FromIni(path);
            var names = _keyset.Names;
            _runner = new AssistantRunner(_gp, cycle, _keyset, names, new HashSet<int>(), SelectedClass.Token,
                m => App.Log.Info("[小助手] " + m));
            _runner.Start();
            StateText = "运行中：" + cycle.Name;
            StateDot = "running";
            Ui.Toast("循环已启动：" + cycle.Name + "（" + cycle.Steps.Count + " 步）");
            OnPropertyChanged(nameof(Running));
            OnPropertyChanged(nameof(CanStart));
            return Task.CompletedTask;
        });
    }

    private void Stop()
    {
        try
        {
            _runner?.Stop();
            _runner?.Dispose();
            _runner = null;
            StateText = "已停止";
            StateDot = "stopped";
            OnPropertyChanged(nameof(Running));
            OnPropertyChanged(nameof(CanStart));
        }
        catch (Exception ex) { Ui.Error("停止失败", ex.Message); }
    }

    /// <summary>页面加载时调用：列出游戏进程。</summary>
    public void RefreshProcesses()
    {
        Processes.Clear();
        foreach (var (pid, name) in AssistantEngine.ListGameProcesses())
            Processes.Add(new GameProcItem { Pid = pid, Name = name });
        OnPropertyChanged(nameof(CanConnect));
    }
}