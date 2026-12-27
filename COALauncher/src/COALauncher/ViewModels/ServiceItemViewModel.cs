using System;
using System.Threading.Tasks;
using System.Windows.Input;
using COALauncher.Core;
using COALauncher.Services;

namespace COALauncher.ViewModels;

//By leewheel 20261214 单个服务（MySQL / 世界服 / 登录服）的界面模型：状态、内存、启停按钮
public sealed class ServiceItemViewModel : ObservableObject
{
    private readonly AppServices _app;
    private readonly Ui _ui;
    private readonly PageViewModel _page;

    public ServiceItemViewModel(AppServices app, Ui ui, PageViewModel page, ServiceConfig config)
    {
        _app = app;
        _ui = ui;
        _page = page;
        Id = config.Id;
        Name = config.Name;
        Port = config.Port;
        HasConsole = config.Console;

        StartCommand = new AsyncCommand(StartAsync, () => CanStart, ex => _ui.Error("启动失败", ex.Message));
        StopCommand = new AsyncCommand(StopAsync, () => CanStop, ex => _ui.Error("停止失败", ex.Message));
        KillCommand = new AsyncCommand(KillAsync, () => State is "foreign", ex => _ui.Error("操作失败", ex.Message));
        //By leewheel 20261225 「文件」按钮与卡片日志都走 DisplayLogFile：登录服展示的是完整的 Auth.log（见 ServerControl.DisplayLogFile 注释）
        OpenLogCommand = new RelayCommand(() => _ui.OpenWithDefault(_app.Server.DisplayLogFile(Id)));
    }

    public string Id { get; }
    public string Name { get; }
    public int Port { get; }
    public bool HasConsole { get; }

    private string _state = "stopped";
    public string State
    {
        get => _state;
        private set
        {
            if (!Set(ref _state, value)) return;
            OnPropertyChanged(nameof(IsRunning));
            OnPropertyChanged(nameof(CanStart));
            OnPropertyChanged(nameof(CanStop));
            OnPropertyChanged(nameof(StateHint));
            UiCommandRefresh.Request();
        }
    }

    public bool IsRunning => State is "running";

    public bool CanStart => State is "stopped" or "foreign";

    public bool CanStop => State is "running" or "starting" or "foreign" or "updating";

    public string StateHint => State switch
    {
        "running" => "运行中",
        "starting" => "启动中",
        "stopping" => "停止中",
        "updating" => "数据库更新中",
        "foreign" => "端口被其它程序占用",
        _ => "已停止",
    };

    private int _pid;
    public int Pid { get => _pid; private set => Set(ref _pid, value); }

    private long _memory;
    public long Memory { get => _memory; private set { if (Set(ref _memory, value)) OnPropertyChanged(nameof(MemoryText)); } }

    //By leewheel 20261214 未运行时留空而不是横杠：横杠孤零零挂在行中会被看成多余符号
    public string MemoryText => Memory > 0 ? $"{Memory / 1048576.0:0} MB" : "";

    private string _other = "";
    public string Other { get => _other; private set { if (Set(ref _other, value)) OnPropertyChanged(nameof(Detail)); } }

    private string _variant = "";
    public string Variant { get => _variant; private set { if (Set(ref _variant, value)) OnPropertyChanged(nameof(Detail)); } }

    public string Detail => !string.IsNullOrEmpty(Other) ? Other : Variant;

    //By leewheel 20261214 卡片里直接显示这个服务的日志尾部：只读文件末尾 16KB，且长度没变就跳过
    private long _logLength = -1;
    private string _logTail = "（还没有日志输出）";
    public string LogTail { get => _logTail; private set => Set(ref _logTail, value); }

    public void RefreshLogTail(int lines = 14)
    {
        //By leewheel 20261225 登录服读 Auth.log（完整），其余读各自的 launcher-<id>.log（原始字节，DecodeLog 自动识别 GBK/UTF-8）
        var file = _app.Server.DisplayLogFile(Id);
        //By leewheel 20261225 服务没在跑时卡片不展示上一轮遗留的旧日志（避免把上次的 Could not bind 之类旧报错当成本次状态）；有进程或运行中才显示
        if (State == "stopped")
        {
            _logLength = -1;
            LogTail = "";
            return;
        }
        try
        {
            var info = new System.IO.FileInfo(file);
            if (!info.Exists)
            {
                _logLength = -1;
                LogTail = "（还没有日志输出）";
                return;
            }
            if (info.Length == _logLength) return;
            _logLength = info.Length;
            var take = (int)Math.Min(info.Length, 16384);
            using var stream = new System.IO.FileStream(file, System.IO.FileMode.Open, System.IO.FileAccess.Read,
                System.IO.FileShare.ReadWrite | System.IO.FileShare.Delete);
            stream.Seek(-take, System.IO.SeekOrigin.End);
            var buffer = new byte[take];
            var read = stream.Read(buffer, 0, take);
            //By leewheel 20261214 中文日志是 GBK 写出来的，统一走 ServerControl.DecodeLog 自动识别编码
            var text = ServerControl.DecodeLog(read == take ? buffer : buffer.Take(read).ToArray()).Replace("\r", "");
            var all = text.Split('\n');
            LogTail = string.Join(Environment.NewLine, all.Skip(Math.Max(0, all.Length - lines - 1))).TrimEnd();
        }
        catch (Exception)
        {
            // 日志被别的进程占着读不了就保持上一次内容，不打扰玩家
        }
    }

    private bool _managed;
    public bool Managed { get => _managed; private set => Set(ref _managed, value); }

    public string PortText => $"端口 {Port}";

    public ICommand StartCommand { get; }
    public ICommand StopCommand { get; }
    public ICommand KillCommand { get; }
    public ICommand OpenLogCommand { get; }

    public void Update(ServiceStatus status)
    {
        if (status == null) return;
        State = status.Updating ? "updating" : status.State;
        Pid = status.Pid;
        Memory = status.MemoryBytes;
        Other = status.Other ?? "";
        Variant = status.Variant ?? "";
        Managed = status.Managed;
    }

    private Task StartAsync() => _page.RunAsync($"正在启动 {Name}…", async () =>
    {
        await _app.Server.StartAsync(Id);
        _ui.Toast($"{Name} 已启动", "ok");
        await _app.Server.RaiseStatusAsync();
    });

    private Task StopAsync() => _page.RunAsync($"正在停止 {Name}…", async () =>
    {
        await _app.Server.StopAsync(Id);
        _ui.Toast($"{Name} 已停止", "info");
    });

    private Task KillAsync() => _page.RunAsync($"正在结束占用 {Port} 端口的进程…", async () =>
    {
        var pid = await _app.Server.KillPortOwnerAsync(Port);
        _ui.Toast($"已结束 PID {pid}", "ok");
    });
}