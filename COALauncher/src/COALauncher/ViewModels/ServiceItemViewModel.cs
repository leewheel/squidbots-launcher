using System;
using System.Linq;
using System.Threading;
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
    //By leewheel 20261228 操作完成后立即刷新全部服务状态与底部状态栏（不再干等 3 秒轮询）
    private readonly Func<bool, Task> _refreshAll;

    public ServiceItemViewModel(AppServices app, Ui ui, PageViewModel page, ServiceConfig config, Func<bool, Task> refreshAll = null)
    {
        _app = app;
        _ui = ui;
        _page = page;
        _refreshAll = refreshAll;
        Id = config.Id;
        Name = config.Name;
        Port = config.Port;
        HasConsole = config.Console;

        StartCommand = new AsyncCommand(StartAsync, () => CanStart, ex => _ui.Error("启动失败", ex.Message));
        StopCommand = new AsyncCommand(StopAsync, () => CanStop, ex => _ui.Error("停止失败", ex.Message));
        KillCommand = new AsyncCommand(KillAsync, () => State is "foreign" && _stopBusy == 0, ex => _ui.Error("操作失败", ex.Message));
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

    //By leewheel 20261228 按钮可用状态由「本服务自己的启动/停止锁」决定，绝不再受 ServerPage.IsBusy 或别的服务启停影响；
    // 启动中（starting）也允许点停止（ServerControl 会把停止标记写入，正在等待就绪的启动循环 1.5 秒内自动中断）。
    public bool CanStart => _startBusy == 0 && _stopBusy == 0 && (State is "stopped" or "foreign");

    public bool CanStop => _stopBusy == 0 && State is "running" or "starting" or "foreign" or "updating";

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

    //By leewheel 20261228 副标题右侧的补充说明（如「外部进程运行中，可直接停止」）
    private string _statusNote = "";
    public string StatusNote { get => _statusNote; private set => Set(ref _statusNote, value); }

    //By leewheel 20261214 卡片里直接显示这个服务的日志尾部：只读文件末尾 16KB，且长度没变就跳过
    private long _logLength = -1;
    private string _logTail = "（还没有日志输出）";
    public string LogTail { get => _logTail; private set => Set(ref _logTail, value); }

    public void RefreshLogTail(int lines = 14)
    {
        //By leewheel 20261225 登录服读 Auth.log（完整），其余读各自的 launcher-<id>.log（原始字节，DecodeLog 自动识别 GBK/UTF-8）
        var file = _app.Server.DisplayLogFile(Id);
        //By leewheel 20261228 不再在「已停止」时清空日志！玩家刚点完停止，正需要看到 Shutdown complete / end 日志确认确实停了
        try
        {
            var extraNote = Id == "mysql" && State == "running" && !Managed
                ? Environment.NewLine + "——— 当前运行的 MySQL 由外部方式（如 1.MySQL.bat）启动，不写入本日志；点「停止」可直接停掉它 ———"
                : "";
            var info = new System.IO.FileInfo(file);
            if (!info.Exists)
            {
                _logLength = -1;
                LogTail = "（还没有启动器日志输出）" + extraNote;
                return;
            }
            if (info.Length == _logLength && LogTail != "")
            {
                if (!string.IsNullOrEmpty(extraNote) && !LogTail.Contains("由外部方式（如 1.MySQL.bat）启动", StringComparison.Ordinal))
                    LogTail = LogTail + extraNote;
                return;
            }
            _logLength = info.Length;
            var take = (int)Math.Min(info.Length, 16384);
            string text;
            using (var stream = new System.IO.FileStream(file, System.IO.FileMode.Open, System.IO.FileAccess.Read,
                System.IO.FileShare.ReadWrite | System.IO.FileShare.Delete))
            {
                stream.Seek(-take, System.IO.SeekOrigin.End);
                var buffer = new byte[take];
                var read = stream.Read(buffer, 0, take);
                //By leewheel 20261214 中文日志是 GBK 写出来的，统一走 ServerControl.DecodeLog 自动识别编码
                text = ServerControl.DecodeLog(read == take ? buffer : buffer.Take(read).ToArray()).Replace("\r", "");
            }
            var all = text.Split('\n');
            var body = string.Join(Environment.NewLine, all.Skip(Math.Max(0, all.Length - lines - 1))).TrimEnd();
            if (string.IsNullOrWhiteSpace(body)) body = "（日志文件为空，等待输出…）";
            // 兼容外部进程运行但本日志末尾恰好是上一轮 Shutdown 的情况
            if (Id == "mysql" && State == "running" && !Managed &&
                (body.EndsWith("MySQL Server - end.", StringComparison.Ordinal) || body.Contains("Shutdown complete", StringComparison.Ordinal)))
                extraNote = Environment.NewLine + "——— 上方是上次启动器记录的停机日志；当前 MySQL 是外部方式启动的（不写入本文件），点「停止」可直接停掉 ———";
            LogTail = body + extraNote;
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
        StatusNote = Id == "mysql" && State == "running" && !Managed ? "外部启动·可停" : "";
    }

    //By leewheel 20261228 每服务独立的启动/停止执行标记：
    // 旧实现全部走 _page.RunAsync（ServerPage.IsBusy 全局锁 + if (IsBusy) return 静默 return），
    // 只要任一卡片在启动（MySQL 最长可等十几分钟）或页面在跑「一键启动」，点任何卡片的「停止」「启动」都会被静默吞掉，表现为「按了也没反应、按停止也不停」。
    private int _startBusy;
    private int _stopBusy;

    private async Task StartAsync()
    {
        if (_stopBusy != 0)
        {
            _ui.Toast($"{Name} 正在停止中，请等它停完再启动。", "info");
            return;
        }
        if (_startBusy != 0)
        {
            _ui.Toast($"{Name} 正在启动中，请稍候（可点「停止」中止启动）。", "info");
            return;
        }

        Interlocked.Exchange(ref _startBusy, 1);
        var stoppedBeforeStart = State == "stopped";
        try
        {
            if (State is "stopped" or "foreign") State = "starting";
            StatusNote = "";
            OnPropertyChanged(nameof(CanStart));
            OnPropertyChanged(nameof(CanStop));
            UiCommandRefresh.Request();

            var result = await Task.Run(() => _app.Server.StartAsync(Id)).ConfigureAwait(false);
            await RunOnUiAsync(async () =>
            {
                await RefreshStatusesSafeAsync();
                if (result != null && !result.Ok) _ui.Toast($"{Name} 启动未完成", "err");
                else _ui.Toast($"{Name} 已启动", "ok");
            });
        }
        catch (Exception ex)
        {
            await RunOnUiAsync(() =>
            {
                // 玩家点了「停止」打断了正在进行的启动：不算启动故障，不弹错误框
                if (_stopBusy != 0 || State == "stopping")
                    _ui.Toast($"{Name} 已按你的要求中止启动。", "info");
                else
                    _ui.Error("启动失败", ex.Message);
                return Task.CompletedTask;
            });
        }
        finally
        {
            Interlocked.Exchange(ref _startBusy, 0);
            await RunOnUiAsync(async () =>
            {
                OnPropertyChanged(nameof(CanStart));
                OnPropertyChanged(nameof(CanStop));
                System.Windows.Input.CommandManager.InvalidateRequerySuggested();
                await RefreshStatusesSafeAsync();
                RefreshLogTail();
                _ = stoppedBeforeStart;
            });
        }
    }

    private async Task StopAsync()
    {
        if (_stopBusy != 0)
        {
            _ui.Toast($"{Name} 正在停止中，请稍候…", "info");
            return;
        }

        Interlocked.Exchange(ref _stopBusy, 1);
        try
        {
            // 立即给视觉反馈（不用等网络/进程扫描结束才变字）
            if (State is "running" or "starting" or "foreign" or "updating") State = "stopping";
            StatusNote = "正在停止…";
            OnPropertyChanged(nameof(CanStop));
            OnPropertyChanged(nameof(CanStart));
            UiCommandRefresh.Request();

            await Task.Run(() => _app.Server.StopAsync(Id)).ConfigureAwait(false);
            await RunOnUiAsync(() =>
            {
                _ui.Toast($"{Name} 已停止", "info");
                return Task.CompletedTask;
            });
        }
        catch (Exception ex)
        {
            _app.Log?.Error($"{Name} 停止失败：{ex.Message}");
            await RunOnUiAsync(() =>
            {
                _ui.Error($"{Name} 停止失败", ex.Message);
                return Task.CompletedTask;
            });
        }
        finally
        {
            Interlocked.Exchange(ref _stopBusy, 0);
            await RunOnUiAsync(async () =>
            {
                OnPropertyChanged(nameof(CanStart));
                OnPropertyChanged(nameof(CanStop));
                System.Windows.Input.CommandManager.InvalidateRequerySuggested();
                await RefreshStatusesSafeAsync();
                // 强制重读一次日志尾部（停止后的 Shutdown 日志立即可见）
                _logLength = -1;
                RefreshLogTail();
            });
        }
    }

    private async Task KillAsync()
    {
        try
        {
            var pid = await Task.Run(() => _app.Server.KillPortOwnerAsync(Port));
            _ui.Toast($"已结束占用 {Port} 端口的进程（PID {pid}）", "ok");
        }
        finally
        {
            await RefreshStatusesSafeAsync();
            _logLength = -1;
            RefreshLogTail();
        }
    }

    private async Task RefreshStatusesSafeAsync()
    {
        try
        {
            // 始终先把自己这张卡的真实状态更新到位，再刷新同页其它卡片与底部状态栏
            var list = await _app.Server.StatusAsync();
            var mine = list.FirstOrDefault(s => s.Id == Id);
            if (mine != null) Update(mine);
            if (_refreshAll != null)
                await _refreshAll(false);
        }
        catch (Exception ex) { _app.Log?.Warn($"刷新 {Name} 状态异常：" + ex.Message); }
    }

    private static Task RunOnUiAsync(Func<Task> action)
    {
        var d = System.Windows.Application.Current?.Dispatcher;
        if (d == null || d.CheckAccess()) return action();
        return d.InvokeAsync(action, System.Windows.Threading.DispatcherPriority.Normal).Task.Unwrap();
    }
}
