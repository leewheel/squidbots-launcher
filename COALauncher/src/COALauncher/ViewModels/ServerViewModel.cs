using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Input;
using System.Windows.Threading;
using COALauncher.Core;
using COALauncher.Services;

namespace COALauncher.ViewModels;

//By leewheel 20261214 服务端页：启停、控制台（stdin/RA）、账号、备份、日志
public sealed class ServerViewModel : PageViewModel
{
    private readonly MainViewModel _main;
    private readonly DispatcherTimer _consoleTimer = new() { Interval = TimeSpan.FromSeconds(2) };

    public ServerViewModel(AppServices app, Ui ui, MainViewModel main) : base(app, ui)
    {
        _main = main;

        StartAllCommand = new AsyncCommand(StartAllAsync, () => !IsBusy, ex => Ui.Error("开服失败", ex.Message));
        StopAllCommand = new AsyncCommand(StopAllAsync, () => !IsBusy, ex => Ui.Error("停服失败", ex.Message));
        RefreshCommand = new AsyncCommand(async () => await _main.RefreshAsync(true), () => !IsBusy);
        KillAllCommand = new AsyncCommand(KillAllAsync, () => !IsBusy, ex => Ui.Error("清理失败", ex.Message));

        //By leewheel 20261225 控制台子页已删（与顶部控制台 TAB 重复），发送命令等交互统一在「控制台」页
        CreateAccountCommand = new AsyncCommand(CreateAccountAsync, () => !IsBusy, ex => Ui.Error("创建账号失败", ex.Message));

        CreateBackupCommand = new AsyncCommand(CreateBackupAsync, () => !IsBusy, ex => Ui.Error("备份失败", ex.Message));
        RestoreBackupCommand = new AsyncCommand(RestoreBackupAsync, () => SelectedBackup != null && !IsBusy, ex => Ui.Error("恢复失败", ex.Message));
        DeleteBackupCommand = new RelayCommand(DeleteBackup, () => SelectedBackup != null);
        OpenBackupFolderCommand = new RelayCommand(() => Ui.OpenFolder(App.Backup.Folder));

        RefreshLogCommand = new AsyncCommand(RefreshLogAsync, () => !IsBusy);
        OpenServerFolderCommand = new RelayCommand(() => Ui.OpenFolder(App.Paths.ServerDir));
        OpenLogsFolderCommand = new RelayCommand(() => Ui.OpenFolder(System.IO.Path.Combine(App.Paths.ServerDir, "logs")));
        //By leewheel 20261214 卡片里的「全部日志」：切到日志子页并选中对应来源
        ShowLogsCommand = new RelayCommand(p => ShowLogs(p as string));
        //By leewheel 20261225 控制台子页与底部世界服输出块已删（与顶部「控制台」TAB 重复），Clear/OpenConsole 命令随之移除

        _consoleTimer.Tick += async (_, _) => await TickAsync();
        _consoleTimer.Start();
        ReloadBackups();
        _ = RefreshLogAsync();
    }

    public ObservableCollection<ServiceItemViewModel> Services => _main.Services;

    //By leewheel 20261229 国度世界服卡片（运行中国度才出现），与主服三卡同页展示
    public ObservableCollection<RealmWorldCard> RealmCards => _main.RealmCards;

    private string _subTab = "services";
    public string SubTab
    {
        get => _subTab;
        set
        {
            if (!Set(ref _subTab, value)) return;
            OnPropertyChanged(nameof(IsServices));
            OnPropertyChanged(nameof(IsAccounts));
            OnPropertyChanged(nameof(IsBackups));
            OnPropertyChanged(nameof(IsLogs));
            //By leewheel 20261224 网络设置子页（原版 network:get / network:save / network:firewall）
            OnPropertyChanged(nameof(IsNetwork));
            if (value == "network") LoadNetwork();
            //End By leewheel
            //By leewheel 20261214 服务子页定时器只负责刷新日志子页（世界服输出已统一到顶部「控制台」TAB）
            if (value == "logs") { _consoleTimer.Start(); _ = TickAsync(); }
            else _consoleTimer.Stop();
            //End By leewheel
        }
    }

    public bool IsServices => SubTab == "services";
    //By leewheel 20261225 IsConsole 已删：服务端子页「控制台」与顶部控制台 TAB 重复
    public bool IsAccounts => SubTab == "accounts";
    public bool IsBackups => SubTab == "backups";
    public bool IsLogs => SubTab == "logs";
    public bool IsNetwork => SubTab == "network";

    //By leewheel 20261224 网络设置（只针对主服，与原版的 network.cjs 一致）
    private string _netMode = "local";
    public string NetMode { get => _netMode; set => Set(ref _netMode, value); }
    private string _netAddress = "127.0.0.1";
    public string NetAddress { get => _netAddress; set => Set(ref _netAddress, value); }
    private string _netName = "AzerothCore";
    public string NetName { get => _netName; set => Set(ref _netName, value); }
    private string _netStatus = "";
    public string NetStatus { get => _netStatus; private set => Set(ref _netStatus, value); }
    public ObservableCollection<string> LanAddresses { get; } = new();

    public ICommand SaveNetworkCommand => new AsyncCommand(SaveNetworkAsync, () => !IsBusy, ex => Ui.Error("保存网络设置失败", ex.Message));
    public ICommand OpenFirewallPortsCommand => new AsyncCommand(OpenFirewallPortsAsync, () => !IsBusy, ex => Ui.Error("开放防火墙失败", ex.Message));
    public ICommand PickLanAddressCommand => new RelayCommand(p => { if (p is string ip) NetAddress = ip; });

    public void LoadNetwork()
    {
        if (string.IsNullOrWhiteSpace(App.Paths.ServerDir)) return;
        try
        {
            var n = App.Network.Read();
            NetMode = n.Mode;
            NetAddress = n.Address;
            NetName = n.Name;
            LanAddresses.Clear();
            foreach (var ip in NetworkService.LanAddresses()) LanAddresses.Add(ip);
            NetStatus = n.Chosen
                ? "已使用保存过的网络设置（Settings\\network.json，更新包不会覆盖）。"
                : "当前按配置文件自动推断（还没手动保存过网络设置）。开放联机时 BindIP 写 0.0.0.0，同时更新 Scripts\\manage.py 与 realmlist。";
        }
        catch (Exception ex) { NetStatus = "读取网络设置失败：" + ex.Message; }
    }

    private async Task SaveNetworkAsync()
    {
        await RunAsync("正在保存网络设置…", async () =>
        {
            var msg = await App.Network.SaveAsync(NetMode, NetAddress, NetName);
            NetStatus = msg;
            Ui.Toast("网络设置已保存", "ok");
        });
    }

    private async Task OpenFirewallPortsAsync()
    {
        await RunAsync("正在放行防火墙端口（请在弹出的 UAC 窗口授权）…", async () =>
        {
            var realms = await App.Realms.ListAsync();
            var ports = realms.Where(r => r.WorldPort > 0).Select(r => r.WorldPort).ToList();
            var msg = await App.Network.OpenFirewallAsync(ports);
            Ui.Info("防火墙已放行", msg);
        });
    }
    //End By leewheel

    public ICommand StartAllCommand { get; }
    public ICommand StopAllCommand { get; }
    public ICommand RefreshCommand { get; }
    public ICommand KillAllCommand { get; }
    //By leewheel 20261225 控制台子页已删：SendCommand / ClearConsoleCommand / OpenConsoleCommand 随之移除
    public ICommand CreateAccountCommand { get; }
    public ICommand CreateBackupCommand { get; }
    public ICommand RestoreBackupCommand { get; }
    public ICommand DeleteBackupCommand { get; }
    public ICommand OpenBackupFolderCommand { get; }
    public ICommand RefreshLogCommand { get; }
    public ICommand OpenServerFolderCommand { get; }
    public ICommand OpenLogsFolderCommand { get; }
    public ICommand ShowLogsCommand { get; }

    private async Task TickAsync()
    {
        //By leewheel 20261226 只有服务端页处于前台且停在日志子页才每 2 秒刷日志（原来切去别的 TAB 仍后台每 2 秒读日志）
        if (IsLogs && _main.SelectedTab == "server") await RefreshLogAsync();
    }

    // ---------------------------------------------------------------- 启停
    //By leewheel 20261228 老大要求「开服改成一键启动服务器」：明确包含主服世界服（includeMainWorld=true），不再只起登录服跳过世界服
    private Task StartAllAsync() => RunAsync("正在一键启动服务器（MySQL 完全就绪 → 登录服 → 主服世界服）…", async () =>
    {
        //By leewheel 20261226 一键启动服务器整体放线程池执行，UI 线程不进入任何同步段
        var progress = new Progress<string>(m => Ui.Toast(m, "info"));
        await Task.Run(() => App.Server.StartAllAsync(progress, includeMainWorld: true));
        await _main.RefreshAsync(false);
        Ui.Toast("服务器已全部启动就绪（MySQL / 登录服 / 世界服）", "ok");
    });

    private Task StopAllAsync() => RunAsync("正在停止服务器（世界服先存档，可能需要一会儿）…", async () =>
    {
        await App.Server.StopAllAsync();
        await _main.RefreshAsync(true);
        Ui.Toast("服务器已全部停止", "info");
    });

    private Task KillAllAsync() => RunAsync("正在结束本整合包目录内的残留进程…", async () =>
    {
        if (!Ui.Confirm("清理残留进程", "会强制结束本整合包目录里的 worldserver / authserver / mysqld。\n正在存档的世界服可能丢一点进度。继续？")) return;
        var killed = await App.Server.KillAllInsideAsync();
        Ui.Toast(killed.Count == 0 ? "没有找到残留进程" : $"已结束 {killed.Count} 个进程", "ok");
        await _main.RefreshAsync(true);
    });

    // ---------------------------------------------------------------- 控制台
    //By leewheel 20261225 服务端子页「控制台」与底部「世界服输出（实时）」整块已删：
    // 世界服输出与发命令统一到顶部「控制台」TAB（ConsoleViewModel），这里不再保留第二份拷贝

    // ---------------------------------------------------------------- 账号
    private string _accountName = "";
    public string AccountName { get => _accountName; set => Set(ref _accountName, value); }

    private string _accountPassword = "";
    public string AccountPassword { get => _accountPassword; set => Set(ref _accountPassword, value); }

    private bool _isGm;
    public bool IsGm { get => _isGm; set => Set(ref _isGm, value); }

    private bool _changePassword;
    public bool ChangePasswordMode { get => _changePassword; set => Set(ref _changePassword, value); }

    private string _accountResult = "";
    public string AccountResult { get => _accountResult; private set => Set(ref _accountResult, value); }

    private Task CreateAccountAsync() => RunAsync("正在创建/修改账号…", async () =>
    {
        var result = await App.Server.CreateAccountAsync(AccountName, AccountPassword, IsGm, ChangePasswordMode);
        AccountResult = result;
        Ui.Toast(ChangePasswordMode ? "账号密码已修改" : "账号已创建", "ok");
        AccountPassword = "";
    });

    // ---------------------------------------------------------------- 备份
    public ObservableCollection<BackupEntry> Backups { get; } = new();

    private BackupEntry _selectedBackup;
    public BackupEntry SelectedBackup
    {
        get => _selectedBackup;
        set { if (Set(ref _selectedBackup, value)) CommandManager.InvalidateRequerySuggested(); }
    }

    private bool _includeWorld = true;
    public bool IncludeWorld { get => _includeWorld; set => Set(ref _includeWorld, value); }

    private string _backupLabel = "";
    public string BackupLabel { get => _backupLabel; set => Set(ref _backupLabel, value); }

    public void ReloadBackups()
    {
        Backups.Clear();
        foreach (var entry in App.Backup.List()) Backups.Add(entry);
    }

    private Task CreateBackupAsync() => RunAsync("正在备份数据库（大存档可能要几分钟）…", async () =>
    {
        var progress = new Progress<string>(m => Ui.Toast(m, "info"));
        var entry = await App.Backup.CreateAsync(IncludeWorld, BackupLabel, progress);
        ReloadBackups();
        SelectedBackup = Backups.FirstOrDefault(b => b.Name == entry.Name);
        Ui.Toast($"备份完成：{entry.Name}", "ok");
    });

    private Task RestoreBackupAsync() => RunAsync("正在恢复数据库…", async () =>
    {
        var entry = SelectedBackup;
        if (entry == null) return;
        if (!Ui.Confirm("恢复备份", $"会用 {entry.Name} 覆盖当前的游戏数据库。\n建议先停掉世界服。继续？")) return;
        var world = Services.FirstOrDefault(s => s.Id == "world");
        if (world != null && world.IsRunning)
        {
            Ui.Toast("先停世界服…", "info");
            await App.Server.StopAsync("world");
            await _main.RefreshAsync(false);
        }
        await App.Backup.RestoreAsync(entry);
        Ui.Toast("数据库已恢复", "ok");
    });

    private void DeleteBackup()
    {
        var entry = SelectedBackup;
        if (entry == null) return;
        if (!Ui.Confirm("删除备份", $"删除 {entry.Name}？这个备份文件会被彻底删除。")) return;
        App.Backup.Remove(entry);
        ReloadBackups();
    }

    // ---------------------------------------------------------------- 日志
    private string _logText = "";
    public string LogText { get => _logText; private set => Set(ref _logText, value); }

    private string _logSource = "world";
    public string LogSource
    {
        get => _logSource;
        set { if (Set(ref _logSource, value)) _ = RefreshLogAsync(); }
    }

    //By leewheel 20261214 服务卡片里的「全部日志」：切到日志子页并定位到这个服务
    public void ShowLogs(string source)
    {
        if (!string.IsNullOrWhiteSpace(source)) _logSource = source;
        OnPropertyChanged(nameof(LogSource));
        SubTab = "logs";
        _ = RefreshLogAsync();
    }

    public async Task RefreshLogAsync()
    {
        try
        {
            if (LogSource == "launcher")
            {
                var file = System.IO.Path.Combine(App.Paths.LogDir, "launcher.log");
                LogText = System.IO.File.Exists(file) ? await TailFileAsync(file, 400) : "启动器还没有写日志。";
            }
            else
            {
                LogText = await App.Server.TailAsync(LogSource, 400);
                if (string.IsNullOrWhiteSpace(LogText)) LogText = "日志还是空的：服务没启动，或者还没开始写。";
            }
        }
        catch (Exception ex)
        {
            LogText = "读取日志失败：" + ex.Message;
        }
    }

    private static async Task<string> TailFileAsync(string file, int lines)
    {
        using var fs = new System.IO.FileStream(file, System.IO.FileMode.Open, System.IO.FileAccess.Read, System.IO.FileShare.ReadWrite);
        var take = Math.Min(fs.Length, 256 * 1024);
        fs.Seek(-take, System.IO.SeekOrigin.End);
        using var reader = new System.IO.StreamReader(fs, System.Text.Encoding.UTF8);
        var text = await reader.ReadToEndAsync();
        var parts = text.Replace("\r\n", "\n").Split('\n');
        return string.Join("\n", parts.Skip(Math.Max(0, parts.Length - lines)));
    }
}