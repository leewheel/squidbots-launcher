using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Input;
using COALauncher.Core;
using COALauncher.Services;

namespace COALauncher.ViewModels;

//By leewheel 20261229 服务端页「国度世界服」卡片：每个运行中的国度一张卡，显示国度名/世界端口/内存/实时日志，支持启动/停止/打开日志目录。
// 与 ServiceItemViewModel（主服三卡）同形，让 ServerView 卡片模板可以复用；状态与日志直接指向该国度自己的目录（Royaumes\{key}\Logs\world-console.log）。
public sealed class RealmWorldCard : ObservableObject
{
    private readonly AppServices _app;
    private readonly Ui _ui;
    private readonly PageViewModel _page;
    private readonly RealmItemViewModel _realm;
    private readonly Func<bool, Task> _refreshAll;

    public RealmWorldCard(AppServices app, Ui ui, PageViewModel page, RealmItemViewModel realm, Func<bool, Task> refreshAll = null)
    {
        _app = app;
        _ui = ui;
        _page = page;
        _realm = realm;
        _refreshAll = refreshAll;
        Key = realm.Key;
        Id = "realm:" + realm.Key;
        Name = "世界服 · " + realm.Name;
        Port = realm.WorldPort;

        StartCommand = new AsyncCommand(StartAsync, () => CanStart, ex => _ui.Error("启动国度世界服失败", ex.Message));
        StopCommand = new AsyncCommand(StopAsync, () => CanStop, ex => _ui.Error("停止国度世界服失败", ex.Message));
        OpenLogCommand = new RelayCommand(() => _ui.OpenFolder(Path.Combine(app.Paths.ServerDir, "Royaumes", Key, "Logs")));
    }

    public string Key { get; }
    public string Id { get; }
    public string Name { get; }
    public int Port { get; }
    public string PortText => $"世界 {Port}";

    //By leewheel 20261229 运行状态跟随国度页（RealmItemViewModel），不自己再探测端口；国度页刷新后这里只是镜像显示。
    public string State => _realm.State;
    public bool IsRunning => State == "running";

    public string StateHint => State switch
    {
        "running" => "运行中",
        "starting" => "启动中",
        "stopping" => "停止中",
        "foreign" => "端口被占用",
        _ => "已停止",
    };

    public string MemoryText => _realm.Memory > 0 ? $"{_realm.Memory / 1048576.0:0} MB" : "";

    private long _logLength = -1;
    private string _logTail = "（还没有日志输出）";
    public string LogTail { get => _logTail; private set => Set(ref _logTail, value); }

    public void RefreshLogTail(int lines = 14)
    {
        try
        {
            var file = Path.Combine(_app.Paths.ServerDir, "Royaumes", Key, "Logs", "world-console.log");
            var info = new FileInfo(file);
            if (!info.Exists) { _logLength = -1; LogTail = "（还没有日志输出）"; return; }
            if (info.Length == _logLength && LogTail != "") return;
            _logLength = info.Length;
            var take = (int)Math.Min(info.Length, 16384);
            string text;
            using (var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                stream.Seek(-take, SeekOrigin.End);
                var buffer = new byte[take];
                var read = stream.Read(buffer, 0, take);
                text = ServerControl.DecodeLog(read == take ? buffer : buffer.Take(read).ToArray()).Replace("\r", "");
            }
            var all = text.Split('\n');
            var body = string.Join(Environment.NewLine, all.Skip(Math.Max(0, all.Length - lines - 1))).TrimEnd();
            LogTail = string.IsNullOrWhiteSpace(body) ? "（日志文件为空，等待输出…）" : body;
        }
        catch { /* 日志被占用读不了就保持上一次内容 */ }
    }

    //By leewheel 20261229 启停按钮与主服卡同款「本卡独立启停锁」：启动中也能点停止（会中止启动），停止中也能点启动（会等它停完）。
    private int _startBusy;
    private int _stopBusy;

    public bool CanStart => _startBusy == 0 && _stopBusy == 0 && State is "stopped" or "foreign";
    public bool CanStop => _stopBusy == 0 && State is "running" or "starting" or "foreign";

    public ICommand StartCommand { get; }
    public ICommand StopCommand { get; }
    public ICommand OpenLogCommand { get; }

    private async Task StartAsync()
    {
        if (_stopBusy != 0) { _ui.Toast($"{Name} 正在停止中，请等它停完再启动。", "info"); return; }
        if (_startBusy != 0) { _ui.Toast($"{Name} 正在启动中，请稍候（可点「停止」中止启动）。", "info"); return; }
        Interlocked.Exchange(ref _startBusy, 1);
        try
        {
            _ui.Toast($"正在启动国度世界服 {Name}…（首次会同步配置，可能要几分钟）", "info");
            await _app.Realms.StartAsync(Key, new Progress<string>(m => _ui.Toast(m, "info")));
            await RefreshStateAsync();
            _ui.Toast($"{Name} 已就绪", "ok");
        }
        catch (Exception ex) { _ui.Error($"{Name} 启动失败", ex.Message); }
        finally
        {
            Interlocked.Exchange(ref _startBusy, 0);
            await RunOnUiAsync(async () =>
            {
                await RefreshStateAsync();
                RefreshLogTail();
                System.Windows.Input.CommandManager.InvalidateRequerySuggested();
            });
        }
    }

    private async Task StopAsync()
    {
        if (_stopBusy != 0) { _ui.Toast($"{Name} 正在停止中，请稍候…", "info"); return; }
        Interlocked.Exchange(ref _stopBusy, 1);
        try
        {
            await _app.Realms.StopAsync(Key);
            await RefreshStateAsync();
            _ui.Toast($"{Name} 已停止", "info");
        }
        catch (Exception ex) { _ui.Error($"{Name} 停止失败", ex.Message); }
        finally
        {
            Interlocked.Exchange(ref _stopBusy, 0);
            await RunOnUiAsync(async () =>
            {
                await RefreshStateAsync();
                _logLength = -1;
                RefreshLogTail();
                System.Windows.Input.CommandManager.InvalidateRequerySuggested();
            });
        }
    }

    //By leewheel 20261229 启停完成后把国度页的状态镜像回来，并刷新底部状态栏；失败不弹窗（真实原因在 Toast 里已报）
    private async Task RefreshStateAsync()
    {
        try
        {
            if (_refreshAll != null) await _refreshAll(false);
            else OnPropertyChanged(nameof(State));
        }
        catch (Exception ex) { _app.Log?.Warn($"刷新 {Name} 状态异常：{ex.Message}"); }
    }

    private static Task RunOnUiAsync(Func<Task> action)
    {
        var d = System.Windows.Application.Current?.Dispatcher;
        if (d == null || d.CheckAccess()) return action();
        return d.InvokeAsync(action, System.Windows.Threading.DispatcherPriority.Normal).Task.Unwrap();
    }
}