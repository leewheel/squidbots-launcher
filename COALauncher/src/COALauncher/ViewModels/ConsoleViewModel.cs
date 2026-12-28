using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Input;
using COALauncher.Core;
using COALauncher.Services;

namespace COALauncher.ViewModels;

//By leewheel 20261214 控制台页：世界服实时输出 + 命令输入 + 常用命令，对齐原版 Console 页
public sealed class ConsoleViewModel : PageViewModel
{
    private readonly AppServices _app;
    private readonly MainViewModel _main;

    private string _log = "";
    private string _filter = "";
    private string _command = "";
    private string _meta = "";
    private string _reply = "";
    private bool _busy;
    private bool _autoScrollLogs = true;
    private long _lastSize = -1;
    private DateTime _lastWrite = DateTime.MinValue;

    public ConsoleViewModel(AppServices app, Ui ui, MainViewModel main) : base(app, ui)
    {
        _app = app;
        _main = main;
        SendCommand = new AsyncCommand(_ => SendAsync());
        InitSql();   //By leewheel 20261216 控制台的 SQL 模式与复制
        ClearCommand = new RelayCommand(_ => { Log = ""; Reply = ""; _lastSize = -1; });
        OpenLogFolderCommand = new RelayCommand(_ => Ui.OpenFolder(System.IO.Path.Combine(_app.Paths.ServerDir, "logs")));
        QuickCommand = new AsyncCommand(p => { Command = p as string ?? ""; return SendAsync(); });
    }

    public ObservableCollection<string> History { get; } = new();

    public AsyncCommand SendCommand { get; }
    public RelayCommand ClearCommand { get; }
    public RelayCommand OpenLogFolderCommand { get; }
    public AsyncCommand QuickCommand { get; }

    public string Log { get => _log; private set => Set(ref _log, value); }
    public bool AutoScrollLogs { get => _autoScrollLogs; set => Set(ref _autoScrollLogs, value); }
    //By leewheel 20261225 命令回复以前只在 SQL 模式显示，服务器命令发出去后回复无处可看（老大实弹：点了发送界面毫无反应）。
    // 现在服务器命令模式也在日志框底部显示「命令回复」条，ShowConsoleReply 控制它是否出现。
    public string Reply { get => _reply; private set { if (Set(ref _reply, value)) OnPropertyChanged(nameof(ShowConsoleReply)); } }
    public bool ShowConsoleReply => !IsSql && !string.IsNullOrEmpty(_reply);
    //End By leewheel
    public string Meta { get => _meta; private set => Set(ref _meta, value); }
    public bool Busy { get => _busy; private set => Set(ref _busy, value); }

    public string Filter
    {
        get => _filter;
        set { if (Set(ref _filter, value)) _ = RefreshAsync(true); }
    }

    public string Command
    {
        get => _command;
        set => Set(ref _command, value);
    }

    /// <summary>定时器每轮调用：Server.log 体积或写入时间变了才重读，避免白白占 CPU。</summary>
    public void Refresh(bool force = false) => _ = RefreshAsync(force);

    //By leewheel 20261226 控制台日志读盘放到后台线程，UI 线程只负责接收结果字符串；加防重入避免每 3 秒叠加读文件
    private bool _refreshingLog;

    public async Task RefreshAsync(bool force = false)
    {
        if (_refreshingLog) return;
        var info = _app.Server.ServerLogInfo();
        if (info == null)
        {
            if (force || _log.Length > 0) { Log = ""; Meta = "还没有 Server.log（世界服还没启动过）。"; }
            return;
        }
        var (size, time) = info.Value;
        Meta = $"Server.log · {(size >= 1024 * 1024 ? $"{size / 1024.0 / 1024.0:F1} MB" : $"{Math.Max(1, size / 1024)} KB")} · 更新于 {time:HH:mm:ss}";
        if (!force && size == _lastSize && time == _lastWrite) return;
        _refreshingLog = true;
        try
        {
            var filter = _filter;
            var text = await Task.Run(() =>
            {
                var raw = _app.Server.ReadServerLog(400);
                if (!string.IsNullOrWhiteSpace(filter))
                {
                    var key = filter.Trim();
                    raw = string.Join("\n", raw.Replace("\r\n", "\n").Split('\n')
                        .Where(l => l.Contains(key, StringComparison.OrdinalIgnoreCase)));
                }
                return raw;
            });
            _lastSize = size;
            _lastWrite = time;
            Log = text;
        }
        catch { }
        finally { _refreshingLog = false; }
    }
    //End By leewheel

    private async Task SendAsync()
    {
        var line = (Command ?? "").Trim();
        if (Busy) return;
        if (Mode == "sql") { await RunSqlAsync(); return; }
        if (line.Length == 0) return;
        Busy = true;
        try
        {
            Reply = await _app.Server.SendConsoleAsync(line);
            History.Insert(0, line);
            while (History.Count > 30) History.RemoveAt(History.Count - 1);
            Command = "";
            Refresh(true);
        }
        catch (Exception ex)
        {
            Reply = ex.Message;
        }
        finally
        {
            Busy = false;
        }
    }

    //By leewheel 20261216 控制台 SQL 模式（原版 console 的第二个标签）：
    //  ① 默认只读：只放行 SELECT / SHOW / DESCRIBE / EXPLAIN，其它语句一律拒绝
    //  ② 勾了「允许修改」才会执行 DML/DDL，执行前先把目标库导出到 Backups\sql\ 一份
    //  ③ 结果显示前 200 行，可复制；跑之前自动确认 MySQL 在跑
    private string _mode = "console";
    public string Mode
    {
        get => _mode;
        set
        {
            if (!Set(ref _mode, value)) return;
            OnPropertyChanged(nameof(IsSql));
            OnPropertyChanged(nameof(ModeHint));
            Reply = "";
            OnPropertyChanged(nameof(ShowConsoleReply));
        }
    }
    public bool IsSql => Mode == "sql";
    public string ModeHint => IsSql
        ? (AllowWrite ? "允许修改：DML/DDL 会执行，执行前自动导出目标库备份。" : "只读：只放行 SELECT / SHOW / DESCRIBE / EXPLAIN。要改数据先勾「允许修改」。")
        : "服务器命令：走远程控制台（RA），比如 `server info`、`announce 你好`、`.save all`。";

    private bool _allowWrite;
    public bool AllowWrite { get => _allowWrite; set { if (Set(ref _allowWrite, value)) OnPropertyChanged(nameof(ModeHint)); } }

    public System.Collections.ObjectModel.ObservableCollection<string> Databases { get; } = new() { "acore_characters", "acore_world", "acore_auth", "acore_playerbots" };
    private string _database = "acore_characters";
    public string Database { get => _database; set => Set(ref _database, value); }

    private string _sqlText = "";
    public string SqlText { get => _sqlText; set => Set(ref _sqlText, value); }

    private bool _sqlBusy;
    public bool SqlBusy { get => _sqlBusy; private set => Set(ref _sqlBusy, value); }

    private async Task RunSqlAsync()
    {
        var sql = (SqlText ?? "").Trim();
        if (sql.Length == 0) { Reply = "先在下面写一条 SQL。"; return; }
        _app.Log.Info("控制台 SQL：" + (sql.Length > 200 ? sql[..200] + "…" : sql) + "（库 " + Database + "）");
        var first = sql.TrimStart('(').Split(' ', '\r', '\n', '\t')[0].ToUpperInvariant();
        var readonlyOk = first is "SELECT" or "SHOW" or "DESCRIBE" or "DESC" or "EXPLAIN" or "WITH";
        //By leewheel 20261224 发布库 3396 绝对只读红线：即使勾了「允许修改」也拒绝一切写库/建表操作
        var sqlPort = _app.Repack.MysqlPort > 0 ? _app.Repack.MysqlPort : 3396;
        if (!readonlyOk && sqlPort == 3396)
        {
            Reply = "安全红线保护：当前数据库端口为 3396（发布只读库），拒绝执行任何修改或建表语句。只读查询（SELECT/SHOW 等）仍可正常使用。";
            Ui.Toast("已拦截对 3396 发布库的写操作", "warn");
            return;
        }
        //End By leewheel
        if (!readonlyOk && !AllowWrite)
        {
            Reply = $"只读模式不执行 {first} 语句。要改数据，先勾上「允许修改」（会先自动备份这个库）。";
            Ui.Toast("只读模式拒绝了修改语句", "warn");
            return;
        }
        SqlBusy = true;
        try
        {
            var db = new Services.MySqlClient(_app.Paths.ServerDir, _app.Repack.MysqlPort > 0 ? _app.Repack.MysqlPort : 3396);
            string backup = "";
            if (!readonlyOk)
            {
                backup = await db.DumpDatabaseAsync(Database);
                Ui.Toast("已备份 " + Database + " → " + System.IO.Path.GetFileName(backup), "ok");
            }
            var result = await db.RunSqlAsync(Database, sql);
            Reply = result + (string.IsNullOrEmpty(backup) ? "" : "\n\n（改前备份：" + backup + "）");
            History.Insert(0, sql);
            while (History.Count > 30) History.RemoveAt(History.Count - 1);
            SqlText = "";
        }
        catch (Exception ex)
        {
            Reply = "执行失败：" + ex.Message;
        }
        finally { SqlBusy = false; }
    }

    public ICommand CopyReplyCommand { get; private set; }
    public ICommand SetModeCommand { get; private set; }

    private void InitSql()
    {
        SetModeCommand = new RelayCommand(p => Mode = p as string ?? "console");
        CopyReplyCommand = new RelayCommand(() =>
        {
            try { System.Windows.Clipboard.SetText(Reply ?? ""); Ui.Toast("已复制结果", "ok"); }
            catch (Exception ex) { Ui.Error("复制失败", ex.Message); }
        });
    }
}