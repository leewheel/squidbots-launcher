using System;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Windows.Input;
using COALauncher.Core;
using COALauncher.Services;

namespace COALauncher.ViewModels;

//By leewheel 20261214 BUG 提交页（对齐原版「BUG提交」）：QQ、标题、描述、截图、附日志，一键打包上传
public sealed class BugReportViewModel : PageViewModel
{
    private readonly BugReportService _service;

    public BugReportViewModel(AppServices app, Ui ui) : base(app, ui)
    {
        _service = new BugReportService(app);
        PickShotsCommand = new RelayCommand(PickShots);
        ClearShotsCommand = new RelayCommand(() => { Screenshots.Clear(); OnPropertyChanged(nameof(ShotText)); });
        SubmitCommand = new AsyncCommand(SubmitAsync, () => !IsBusy && !string.IsNullOrWhiteSpace(Title), ex => Ui.Error("提交失败", ex.Message));
        SaveOnlyCommand = new AsyncCommand(() => SubmitCoreAsync(upload: false), () => !IsBusy && !string.IsNullOrWhiteSpace(Title), ex => Ui.Error("打包失败", ex.Message));
        EnvPreviewCommand = new RelayCommand(() =>
        {
            var env = _service.Collect(true);
            Ui.Info("环境信息（会自动附在包里）",
                $"启动器版本：{env.LauncherVersion}\n" +
                $"核心版本：{(string.IsNullOrWhiteSpace(env.CoreVersion) ? "未知" : env.CoreVersion)}\n" +
                $"机器人版本：{(string.IsNullOrWhiteSpace(env.BotsVersion) ? "未知" : env.BotsVersion)}\n" +
                $"运行目录：{env.WorkDir}\n" +
                $"系统：{env.OSInfo} ({env.Arch})\n" +
                $"worldserver.exe：{(env.WorldServerExists ? $"{env.WorldServerSize / 1048576.0:0.0} MB / {env.WorldServerTime}\nMD5：{env.WorldServerMd5}" : "未找到")}\n" +
                $"客户端：{env.ClientInfo}\n" +
                $"最近崩溃：{(env.RecentCrashes.Count == 0 ? "无" : string.Join("；", env.RecentCrashes))}");
        });
    }

    public ICommand PickShotsCommand { get; }
    public ICommand ClearShotsCommand { get; }
    public ICommand SubmitCommand { get; }
    public ICommand SaveOnlyCommand { get; }
    public ICommand EnvPreviewCommand { get; }

    private string _qq = "";
    public string QQ { get => _qq; set => Set(ref _qq, value); }

    private string _title = "";
    public string Title
    {
        get => _title;
        set
        {
            if (Set(ref _title, value)) CommandManager.InvalidateRequerySuggested();
        }
    }

    private string _description = "";
    public string Description { get => _description; set => Set(ref _description, value); }

    private bool _includeLogs = true;
    public bool IncludeLogs { get => _includeLogs; set => Set(ref _includeLogs, value); }

    public ObservableCollection<string> Screenshots { get; } = new();

    //By leewheel 20261229 提交时自动带入的三项版本（启动器 / 核心 / 机器人），页面直接展示给玩家看
    public string AutoAttachText => "提交时自动附带：" + _service.AttachSummary();
    //End By leewheel

    public string ShotText => Screenshots.Count == 0 ? "没有截图（建议附一张出问题的画面）" : $"已选 {Screenshots.Count} 张截图";

    private string _result = "";
    public string Result { get => _result; private set => Set(ref _result, value); }

    private void PickShots()
    {
        var files = Ui.PickFiles("选择截图（可多选）", "图片|*.png;*.jpg;*.jpeg;*.bmp");
        foreach (var file in files.Where(f => !Screenshots.Contains(f))) Screenshots.Add(file);
        OnPropertyChanged(nameof(ShotText));
    }

    private Task SubmitAsync() => SubmitCoreAsync(upload: true);

    private Task SubmitCoreAsync(bool upload) => RunAsync(upload ? "正在打包并上传…" : "正在打包…", async () =>
    {
        var progress = new Progress<string>(m => BusyText = m);
        var result = await _service.SubmitAsync(QQ, Title, Description, IncludeLogs, Screenshots.ToList(),
            BugReportService.DefaultEndpoint, upload, progress);
        Result = result.Message;
        if (result.Ok)
        {
            Notify(result.Message, "ok");
            if (upload) Ui.Info("提交完成", $"提交成功，管理员会按 QQ 号联系你。\n\n打包文件：{result.ZipPath}");
            else Ui.Info("打包完成", "已经生成 zip：" + result.ZipPath + "\n可以手动发给管理员。");
        }
        else
        {
            Notify("提交失败", "err");
            Ui.Error("提交失败", result.Message + "\n\n打包文件还在：" + result.ZipPath);
        }
    });
}