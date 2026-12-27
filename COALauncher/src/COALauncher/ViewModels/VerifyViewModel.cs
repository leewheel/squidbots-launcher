using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Input;
using COALauncher.Core;
using COALauncher.Services;

namespace COALauncher.ViewModels;

//By leewheel 20261214 诊断页：一条条告诉你“为什么起不来”，能修的直接给按钮
public sealed class VerifyViewModel : PageViewModel
{
    private readonly MainViewModel _main;

    public VerifyViewModel(AppServices app, Ui ui, MainViewModel main) : base(app, ui)
    {
        _main = main;
        RunCommand = new AsyncCommand(RunAsync, () => !IsBusy, ex => Ui.Error("诊断失败", ex.Message));
        FixCommand = new AsyncCommand(FixAsync, _ => !IsBusy, ex => Ui.Error("修复失败", ex.Message));
        OpenLogsCommand = new RelayCommand(() => Ui.OpenFolder(System.IO.Path.Combine(App.Paths.ServerDir, "logs")));
        CopyCommand = new RelayCommand(CopyReport);
        //By leewheel 20261224 原版 verify:cleanLogs / verify:archiveCrashes / support:report
        CleanLogsCommand = new AsyncCommand(CleanLogsAsync, () => !IsBusy, ex => Ui.Error("清理日志失败", ex.Message));
        ArchiveCrashesCommand = new AsyncCommand(ArchiveCrashesAsync, () => !IsBusy, ex => Ui.Error("归档崩溃报告失败", ex.Message));
        SupportReportCommand = new AsyncCommand(SupportReportAsync, () => !IsBusy, ex => Ui.Error("生成支持报告失败", ex.Message));
        //End By leewheel
    }

    public ICommand CleanLogsCommand { get; }
    public ICommand ArchiveCrashesCommand { get; }
    public ICommand SupportReportCommand { get; }

    private Task CleanLogsAsync() => base.RunAsync("正在清理旧日志…", async () =>
    {
        if (!Ui.Confirm("清理旧日志？", "会删除服务端各 Logs 目录下轮转过期的旧日志（.1 / .log.1 等）；当前正在写入的大日志只有服务器全停时才会删除。角色数据与配置不受影响。")) return;
        var (deleted, freed, kept, worldOn) = await App.MaintenanceExtras.CleanLogsAsync();
        Ui.Toast($"清理完成：删除 {deleted} 个文件，释放 {freed / 1048576.0:0.0} MB" + (kept > 0 ? $"，保留 {kept} 个（{(worldOn ? "服务器在运行，当前大日志已保留" : "被占用")}）" : ""), "ok");
        await LoadAsync();
    });

    private Task ArchiveCrashesAsync() => base.RunAsync("正在归档崩溃报告…", async () =>
    {
        var moved = await Task.Run(() => App.MaintenanceExtras.ArchiveCrashes());
        Ui.Toast(moved == 0 ? "没有找到未归档的崩溃文件（.txt / .dmp）。" : $"已把 {moved} 个崩溃文件移到各自 Crashes\\archive 目录。", "ok");
        await LoadAsync();
    });

    private Task SupportReportAsync() => base.RunAsync("正在打包支持报告…", async () =>
    {
        var stamp = DateTime.Now.ToString("yyyyMMddHHmm");
        var dlg = new Microsoft.Win32.SaveFileDialog { Title = "保存支持报告", FileName = $"support-{stamp}.zip", Filter = "压缩包 (*.zip)|*.zip", DefaultExt = ".zip" };
        if (dlg.ShowDialog() != true) return;
        var save = dlg.FileName;
        var client = await App.Client.InfoAsync();
        var statuses = await App.Server.StatusAsync();
        var botsVersion = (JsonUtil.ReadNode(System.IO.Path.Combine(App.Paths.ServerDir ?? "", "CoA-Bots", "release.json")) as System.Text.Json.Nodes.JsonObject)?["version"]?.GetValue<string>() ?? "";
        await App.MaintenanceExtras.BuildSupportReportAsync(save, client.Exists ? client.Root : "", client.RealmlistValue ?? "", new System.Collections.Generic.List<ServiceStatus>(statuses), botsVersion);
        Ui.Info("支持报告已生成", $"已打包到：\n{save}\n\n（日志中敏感密码字段已自动脱敏）");
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", $"/select,\"{save}\"") { UseShellExecute = true }); } catch { }
    });

    public ObservableCollection<DiagnosticItem> Items { get; } = new();

    private string _summary = "点「开始检查」扫一遍环境。";
    public string Summary { get => _summary; private set => Set(ref _summary, value); }

    private int _errors;
    public int Errors { get => _errors; private set => Set(ref _errors, value); }

    private int _warnings;
    public int Warnings { get => _warnings; private set => Set(ref _warnings, value); }

    public ICommand RunCommand { get; }
    public ICommand FixCommand { get; }
    public ICommand OpenLogsCommand { get; }
    public ICommand CopyCommand { get; }

    public Task RunAsync()
    {
        HasRunOnce = true;
        return base.RunAsync("正在检查环境…（目录、端口、数据库、客户端、补丁档）", LoadAsync);
    }

    //By leewheel 20261226 切到诊断页不再每次重跑 6 秒全盘/MPQ/防火墙扫描：只有第一次进入自动体检一次，
    // 之后切回来直接看上次结果，玩家可点「开始检查」手动重跑（与数据页首次加载口径一致）。
    public bool HasRunOnce { get; private set; }

    public Task EnterAsync() => HasRunOnce ? Task.CompletedTask : RunAsync();
    //End By leewheel

    private async Task LoadAsync()
    {
        //By leewheel 20261214 诊断要在后台线程跑：里面要枚举几 GB 的 MPQ 补丁档、读日志、连库，
        // 留在 UI 线程会把窗口顶成「无响应」（实测点诊断后整窗卡死）
        var list = await Task.Run(() => App.Diagnostics.RunAsync());
        Items.Clear();
        foreach (var item in list.OrderBy(i => i.Level == "error" ? 0 : i.Level == "warn" ? 1 : 2)) Items.Add(item);
        Errors = list.Count(i => i.Level == "error");
        Warnings = list.Count(i => i.Level == "warn");
        Summary = Errors == 0 && Warnings == 0
            ? $"全部正常（{list.Count} 项检查通过）。"
            : $"发现 {Errors} 个问题、{Warnings} 个提醒（共 {list.Count} 项检查）。带按钮的直接点就能修。";
    }

    private Task FixAsync(object parameter) => base.RunAsync("正在修复…", async () =>
    {
        if (parameter is not DiagnosticItem item) return;
        var message = await App.Diagnostics.FixAsync(item.FixId);
        if (string.IsNullOrWhiteSpace(message)) { Ui.Info("没有可自动修复的项", item.Detail); return; }
        Ui.Toast(message, "ok");
        if (item.FixId == "locate-client")
        {
            var dir = Ui.PickFolder("选择游戏客户端目录（含 Data 的那一层）", App.Paths.ClientDir);
            if (!string.IsNullOrWhiteSpace(dir)) { App.SetClientDir(dir); Ui.Toast("客户端目录已更新", "ok"); }
        }
        await LoadAsync();
        await _main.RefreshAsync(true);
    });

    private void CopyReport()
    {
        if (Items.Count == 0) return;
        var text = string.Join(Environment.NewLine, Items.Select(i => $"[{i.Level}] {i.Title}：{i.Detail}"));
        try
        {
            System.Windows.Clipboard.SetText(text);
            Ui.Toast("检查结果已复制到剪贴板", "ok");
        }
        catch (Exception ex)
        {
            Ui.Error("复制失败", ex.Message);
        }
    }
}