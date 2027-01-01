using System;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Windows;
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
        //By leewheel 20261230 必填校验：QQ/标题/详细描述没填全，提交按钮直接灰掉不可点
        SubmitCommand = new RelayCommand(() => _ = SubmitCoreAsync(true), () => CanSubmit);
        SaveOnlyCommand = new RelayCommand(() => _ = SubmitCoreAsync(false), () => CanSubmit);
        //End By leewheel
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

        //By leewheel 20270101 老大要求1：BUG 页醒目展示 玩家/GitHub 的核心与启动器版本（四项）。
        //  玩家核心版本落后 GitHub 时：开始输入即弹一次主题确认框——
        //  取消 → 锁定三个输入框拒绝填写；确定 → 可填写，提交标题自动加「玩家版本落后于主版本」。
        LauncherLocalText = LauncherUpdateService.CurrentVersion();
        CoreLocalText = string.IsNullOrWhiteSpace(App.Repack?.CoreVersion) ? "未知" : App.Repack.CoreVersion;
        _ = LoadRemoteVersionsAsync();
        //End By leewheel
    }

    public ICommand PickShotsCommand { get; }
    public ICommand ClearShotsCommand { get; }
    public ICommand SubmitCommand { get; }
    public ICommand SaveOnlyCommand { get; }
    public ICommand EnvPreviewCommand { get; }

    private string _qq = "";
    public string QQ
    {
        get => _qq;
        set { if (Set(ref _qq, value)) OnInputChanged(); }
    }

    private string _title = "";
    public string Title
    {
        get => _title;
        set { if (Set(ref _title, value)) OnInputChanged(); }
    }

    private string _description = "";
    public string Description
    {
        get => _description;
        set { if (Set(ref _description, value)) OnInputChanged(); }
    }

    /// <summary>服务端明确要求 QQ号、标题、详细描述均为必填，三项齐了才允许点提交/打包；版本落后被拒时锁定不可提交。</summary>
    public bool CanSubmit =>
        !InputsLocked &&
        !string.IsNullOrWhiteSpace(QQ) &&
        !string.IsNullOrWhiteSpace(Title) &&
        !string.IsNullOrWhiteSpace(Description);

    //By leewheel 20270101 版本横幅与落后拦截（详见构造函数注释）
    public string LauncherLocalText { get; private set; } = "";
    public string LauncherRemoteText { get; private set; } = "查询中…";
    public string CoreLocalText { get; private set; } = "";
    public string CoreRemoteText { get; private set; } = "查询中…";

    /// <summary>玩家核心版本落后于 GitHub 最新核心包（按 yyyyMMdd 日期比较）。</summary>
    public bool VersionOutdated { get; private set; }

    /// <summary>落后且玩家在确认框点了「取消」→ 三个输入框锁定，拒绝填写。</summary>
    public bool InputsLocked => VersionOutdated && _outdatedPrompted && !_outdatedAllowed;

    /// <summary>输入框可用性（落后被拒时为 false，输入框整体禁用）。</summary>
    public bool InputsOpen => !InputsLocked;

    public string OutdatedHint => VersionOutdated
        ? "⚠ 你的核心版本落后于 GitHub 最新版，建议先到「更新」页更新后再提交。开始填写会弹出确认。"
        : "";

    private bool _outdatedPrompted;
    private bool _outdatedAllowed;

    private async Task LoadRemoteVersionsAsync()
    {
        try
        {
            var li = await App.LauncherUpdate.CheckAsync().ConfigureAwait(true);
            LauncherRemoteText = string.IsNullOrWhiteSpace(li?.Version) ? "获取失败" : li.Version;
        }
        catch { LauncherRemoteText = "获取失败"; }
        OnPropertyChanged(nameof(LauncherRemoteText));

        try
        {
            var st = await App.Update.CheckAsync().ConfigureAwait(true);
            var latest = st?.Latest;
            CoreRemoteText = latest == null
                ? "获取失败"
                : (string.IsNullOrWhiteSpace(latest.Version) ? (latest.AssetName ?? latest.Tag) : latest.Version);
            var local = CoreDateOf(CoreLocalText);
            var remote = latest == null ? null
                : CoreDateOf(latest.Tag) ?? CoreDateOf(latest.AssetName) ?? CoreDateOf(latest.Version);
            VersionOutdated = local.HasValue && remote.HasValue && remote.Value > local.Value;
        }
        catch { CoreRemoteText = "获取失败"; VersionOutdated = false; }
        OnPropertyChanged(nameof(CoreRemoteText));
        OnPropertyChanged(nameof(VersionOutdated));
        OnPropertyChanged(nameof(OutdatedHint));
        OnPropertyChanged(nameof(InputsLocked));
        OnPropertyChanged(nameof(InputsOpen));
        CommandManager.InvalidateRequerySuggested();
    }

    /// <summary>从字符串里抠前 8 位数字当 yyyyMMdd（"2026.12.31"→20261231、"CoA-Update-2026.12.30-all"→20261230）。</summary>
    private static int? CoreDateOf(string text)
    {
        var digits = new string((text ?? "").Where(char.IsDigit).ToArray());
        return digits.Length >= 8 && int.TryParse(digits[..8], out var v) ? v : null;
    }
    //End By leewheel

    private void OnInputChanged()
    {
        //By leewheel 20270101 核心版本落后：第一次产生输入时弹一次主题确认框（只弹一次）
        if (VersionOutdated && !_outdatedPrompted
            && (!string.IsNullOrWhiteSpace(QQ) || !string.IsNullOrWhiteSpace(Title) || !string.IsNullOrWhiteSpace(Description)))
        {
            _outdatedPrompted = true;
            var ok = Ui.Confirm("版本提示",
                "你的版本没有更新到最新版，你确定需要填写BUG信息吗？\n\n" +
                $"本地核心：{CoreLocalText}\nGitHub 最新核心：{CoreRemoteText}\n\n" +
                "建议先在「更新」页更新到最新版再提交，旧版本的日志可能无法定位最新问题。");
            _outdatedAllowed = ok;
            OnPropertyChanged(nameof(InputsLocked));
            OnPropertyChanged(nameof(InputsOpen));
            if (!ok)
            {
                // 拒绝填写：清掉已输入内容并锁定输入框（老大要求：拒绝其提交 BUG）
                _qq = ""; _title = ""; _description = "";
                OnPropertyChanged(nameof(QQ));
                OnPropertyChanged(nameof(Title));
                OnPropertyChanged(nameof(Description));
            }
        }
        OnPropertyChanged(nameof(CanSubmit));
        CommandManager.InvalidateRequerySuggested();
    }

    //By leewheel 20261231 老大定规：服务端日志/WTF/当天错误强制附带，不给玩家选（UI 开关已移除）
    public bool IncludeLogs => true;

    public ObservableCollection<string> Screenshots { get; } = new();

    //By leewheel 20261229 提交时自动带入的三项版本（启动器 / 核心 / 机器人），页面直接展示给玩家看
    public string AutoAttachText => "提交时自动附带：" + _service.AttachSummary();
    //End By leewheel

    public string ShotText => Screenshots.Count == 0 ? "没有截图（建议附一张出问题的画面）" : $"已选 {Screenshots.Count} 张截图";

    private string _result = "";
    public string Result { get => _result; private set => Set(ref _result, value); }

    //By leewheel 20261230 查询码这里只保留「内部持有」一个字段，不再对外暴露属性。
    // 老大要求：查询码这类东西不显示在界面上，也不要给复制按钮。
    // 真正落盘在 BugCredentialStore 的加密保险箱（Server\configs\coa-cred.dat）。
    private string AccessCode = "";

    //==================== 我的提交与处理结果（老大第3条） ====================
    //By leewheel 20261230
    // 数据源是本机凭证库（只有本机提交过的记录），不需要玩家抄查询码。
    // 刷新限流：按条 30 秒，打开卡片的那一次也计入冷却（服务层统一判定）。
    //End By leewheel

    /// <summary>列表项（包一层，便于显示刷新倒计时等界面状态）</summary>
    public sealed class ResultRowItem : ObservableObject
    {
        private int _cooldown;
        private string _statusText = "";
        private string _statusTone = "";
        private string _summary = "";
        private string _fixNote = "";
        private string _description = "";
        private string _newestNote = "";
        private string _fixVersion = "";
        private bool _expanded;

        public string Code { get; init; } = "";
        //By leewheel 20261230 标题/单号允许刷新后回填（服务端返回的标题、单号可能补上本地缺失的值）
        private string _title = "";
        private int _serverId;
        public string Title { get => _title; set => Set(ref _title, value); }
        public string CreatedText { get; init; } = "";
        public int ServerId { get => _serverId; set => Set(ref _serverId, value); }

        /// <summary>剩余冷却秒数，0 表示可刷新</summary>
        public int Cooldown
        {
            get => _cooldown;
            set { if (Set(ref _cooldown, value)) { OnPropertyChanged(nameof(CanRefresh)); OnPropertyChanged(nameof(RefreshText)); } }
        }

        public bool CanRefresh => _cooldown <= 0;
        public string RefreshText => _cooldown <= 0 ? "刷新" : $"{_cooldown}s";

        public string StatusText { get => _statusText; set => Set(ref _statusText, value); }
        public string StatusTone { get => _statusTone; set => Set(ref _statusTone, value); }
        /// <summary>一句话摘要（修复说明 / 处理进展最后一条）</summary>
        public string Summary { get => _summary; set => Set(ref _summary, value); }

        //By leewheel 20261230 老大问「哪里可以看到处理说明」，这里补齐可展开的详情。
        /// <summary>管理员填写的处理说明（服务端 fix_note，可能为空）</summary>
        public string FixNote
        {
            get => _fixNote;
            set
            {
                if (!Set(ref _fixNote, value)) return;
                OnPropertyChanged(nameof(HasFixNote));
                OnPropertyChanged(nameof(HasDetail));
            }
        }

        /// <summary>我提交时的详细描述（服务端 description，回显方便对照）</summary>
        public string Description { get => _description; set => Set(ref _description, value); }

        /// <summary>处理进展记录，最新一条（服务端 notes[n-1].note）</summary>
        public string NewestNote { get => _newestNote; set => Set(ref _newestNote, value); }

        /// <summary>修复版本（服务端 fix_version，可能为空）</summary>
        public string FixVersion { get => _fixVersion; set => Set(ref _fixVersion, value); }

        public bool HasFixNote => !string.IsNullOrWhiteSpace(_fixNote);
        public bool HasDescription => !string.IsNullOrWhiteSpace(_description);
        public bool HasNewestNote => !string.IsNullOrWhiteSpace(_newestNote);
        public bool HasFixVersion => !string.IsNullOrWhiteSpace(_fixVersion);

        /// <summary>有任何可展开的详情就显示「展开」入口</summary>
        public bool HasDetail => HasFixNote || HasDescription || HasNewestNote || HasFixVersion;

        /// <summary>单条是否展开详情（默认收起，避免列表一屏全是字）</summary>
        public bool Expanded
        {
            get => _expanded;
            set
            {
                if (!Set(ref _expanded, value)) return;
                OnPropertyChanged(nameof(ExpandText));
            }
        }

        public string ExpandText => _expanded ? "收起" : "展开";

        /// <summary>展开/收起本条详情（放在行对象上，DataTemplate 里直接绑，不用找祖先 DataContext）</summary>
        public System.Windows.Input.ICommand ToggleExpandCommand =>
            new RelayCommand(() => Expanded = !Expanded);
    }

    public ObservableCollection<ResultRowItem> ResultRows { get; } = new();

    private bool _resultsLoaded;
    public bool HasResultRows => ResultRows.Count > 0;

    private string _resultHint = "点「刷新」查看处理进度";
    public string ResultHint { get => _resultHint; private set => Set(ref _resultHint, value); }

    /// <summary>卡片是否展开（展开时若冷却已过会自动刷一次）</summary>
    private bool _resultExpanded = true;
    public bool ResultExpanded
    {
        get => _resultExpanded;
        set { if (Set(ref _resultExpanded, value) && value) _ = RefreshResultsGuardedAsync(silent: true); }
    }

    public ICommand ToggleResultCommand => new RelayCommand(() => ResultExpanded = !ResultExpanded);
    public ICommand RefreshResultsCommand => new RelayCommand(() => _ = RefreshResultsGuardedAsync(false));

    public ICommand ClearLocalResultsCommand => new RelayCommand(() =>
    {
        if (!Ui.Confirm("清空本地记录", "只清掉本机保存的提交记录列表，服务器上的反馈不会被删除。\n" +
                                   "清空后本机将无法再查看这些反馈的处理结果。\n\n确定继续吗？")) return;
        App.BugCredentials?.Clear();
        ResultRows.Clear();
        OnPropertyChanged(nameof(HasResultRows));
        ResultHint = "本机没有提交记录";
        Notify("本地记录已清空", "ok");
    });

    private System.Threading.Timer _cooldownTimer;

    /// <summary>启动倒计时（每秒把各行的剩余秒数减一，直到全部归零后自停）</summary>
    private void EnsureCooldownTimer()
    {
        if (_cooldownTimer != null) return;
        _cooldownTimer = new System.Threading.Timer(_ =>
        {
            var changed = false;
            foreach (var row in ResultRows)
            {
                if (row.Cooldown <= 0) continue;
                var next = App.BugResults?.SecondsUntilRefreshable(row.Code) ?? 0;
                if (next != row.Cooldown) { row.Cooldown = next; changed = true; }
            }
            if (changed) UiCommandRefresh.Request();
        }, null, 1000, 1000);
    }

    /// <summary>把本地凭证里的记录铺到列表上（不联网）</summary>
    private void LoadRowsFromLocal()
    {
        ResultRows.Clear();
        var items = App.BugCredentials?.Items ?? Array.Empty<BugCredentialStore.Entry>();
        foreach (var e in items)
        {
            ResultRows.Add(new ResultRowItem
            {
                Code = e.Code,
                Title = string.IsNullOrWhiteSpace(e.Title) ? "（无标题）" : e.Title,
                CreatedText = e.CreatedAt > 0
                    ? DateTimeOffset.FromUnixTimeSeconds(e.CreatedAt).ToLocalTime().ToString("yyyy-MM-dd HH:mm")
                    : "",
                ServerId = e.ServerId,
                StatusText = string.IsNullOrWhiteSpace(e.StatusText) ? "尚未查询" : e.StatusText,
                StatusTone = e.Status,
                Summary = string.IsNullOrWhiteSpace(e.FixNote) ? "" : e.FixNote,
                //By leewheel 20261230 离线时也把上次缓存的处理说明/版本铺上，别只给个空摘要
                FixNote = e.FixNote,
                FixVersion = e.FixVersion,
                Cooldown = App.BugResults?.SecondsUntilRefreshable(e.Code) ?? 0,
            });
        }
        OnPropertyChanged(nameof(HasResultRows));
        if (ResultRows.Count == 0) ResultHint = "本机没有提交记录";
        EnsureCooldownTimer();
    }

    /// <summary>刷新处理结果（受 30 秒按条限流约束）</summary>
    private async Task RefreshResultsGuardedAsync(bool silent)
    {
        if (ResultRows.Count == 0) LoadRowsFromLocal();
        if (ResultRows.Count == 0)
        {
            ResultHint = "本机没有提交记录";
            return;
        }

        var codes = ResultRows.Select(r => r.Code).ToList();
        var res = await App.BugResults.FetchAsync(codes);

        if (res.Throttled)
        {
            // 冷却中：只更新倒计时，不报错（老大要求「强制 30 秒一次」，界面要说明原因）
            foreach (var row in ResultRows)
                row.Cooldown = App.BugResults.SecondsUntilRefreshable(row.Code);
            ResultHint = $"每 30 秒可刷新一次，{res.WaitSeconds} 秒后重试";
            EnsureCooldownTimer();
            return;
        }

        if (!res.Ok)
        {
            ResultHint = res.Message;
            return;
        }

        // 用服务端最新结果回填
        foreach (var row in ResultRows)
        {
            var it = res.Items.FirstOrDefault(x =>
                string.Equals(x.Code, row.Code, StringComparison.OrdinalIgnoreCase));
            row.Cooldown = App.BugResults.SecondsUntilRefreshable(row.Code);
            if (it == null)
            {
                row.StatusText = "查不到（可能已被删除）";
                row.StatusTone = "mute";
                continue;
            }
            row.StatusText = string.IsNullOrWhiteSpace(it.StatusText) ? it.Status : it.StatusText;
            row.StatusTone = it.Status;
            //By leewheel 20261230 用服务端返回的标题/单号回填，保证界面「编号 → 标题」始终对得上
            if (!string.IsNullOrWhiteSpace(it.Title)) row.Title = it.Title;
            if (it.Id > 0 && it.Id != row.ServerId) row.ServerId = it.Id;
            //By leewheel 20261230 摘要优先级：管理员写的处理说明 > 最新一条处理进展 > 空。
            // 以前只取 fix_note，管理员只加进展没写说明时列表就一片空白，
            // 而状态文案又写着「具体见处理说明」，玩家自然找不到说明在哪。
            row.FixNote = it.FixNote;
            row.FixVersion = it.FixVersion;
            row.Description = it.Description;
            row.NewestNote = it.Notes.Count > 0 ? it.Notes[^1].Text : "";
            row.Summary = !string.IsNullOrWhiteSpace(it.FixNote)
                ? it.FixNote
                : (!string.IsNullOrWhiteSpace(row.NewestNote) ? row.NewestNote : "");
        }

        _resultsLoaded = true;
        ResultHint = "已更新 · " + DateTime.Now.ToString("HH:mm:ss") + "（每 30 秒可刷新一次）";
        EnsureCooldownTimer();
        if (!silent) Notify("处理结果已更新", "ok");
    }

    /// <summary>进入页面时初始化结果区（首次拉一次，受同一套限流约束）</summary>
    public void InitResults()
    {
        LoadRowsFromLocal();
        if (ResultRows.Count > 0 && !_resultsLoaded) _ = RefreshResultsGuardedAsync(silent: true);
    }
    //End By leewheel

    /// <summary>
    /// 清空表单输入（提交成功后调用）。
    /// 只清「这次填的内容」，不动查询码卡片与本机提交列表 —— 那两个是凭证，必须留着让玩家查进度。
    /// </summary>
    private void ResetInputs()
    {
        QQ = "";
        Title = "";
        Description = "";
        Screenshots.Clear();
        OnPropertyChanged(nameof(ShotText));
        // 按钮可用性跟着三项必填走，统一刷一次，避免清空后按钮仍亮着
        OnInputChanged();
    }

    private void PickShots()
    {
        var files = Ui.PickFiles("选择截图（可多选）", "图片|*.png;*.jpg;*.jpeg;*.bmp");
        foreach (var file in files.Where(f => !Screenshots.Contains(f))) Screenshots.Add(file);
        OnPropertyChanged(nameof(ShotText));
    }

    private Task SubmitCoreAsync(bool upload) => RunAsync(upload ? "正在打包并上传…" : "正在打包…", async () =>
    {
        //兜底：页面按钮已禁用，这里再拦一次，避免空内容发出去被服务端 400 拒绝
        if (!CanSubmit)
        {
            Notify("请填写完整", "err");
            Ui.ErrorPlain("填写不完整", "请填写 QQ 号、一句话标题和详细描述后再提交。");
            return;
        }
        var progress = new Progress<string>(m => BusyText = m);
        //By leewheel 20270101 版本落后且玩家坚持提交：标题自动加上「玩家版本落后于主版本」，管理员一眼识别
        var submitTitle = Title;
        if (VersionOutdated && _outdatedAllowed && !submitTitle.Contains("玩家版本落后于主版本", StringComparison.Ordinal))
            submitTitle = "【玩家版本落后于主版本】 " + submitTitle;
        var result = await _service.SubmitAsync(QQ, submitTitle, Description, IncludeLogs, Screenshots.ToList(),
            BugReportService.DefaultEndpoint, upload, progress);
        Result = result.Message;
        if (result.Ok)
        {
            Notify(result.Message, "ok");
            if (upload)
            {
                //By leewheel 20261230 查询码只在内部流转，不显示、不复制、不进剪贴板。
                // 落盘由 BugCredentials 负责（AES 密文写 Server\configs\coa-cred.dat）。
                AccessCode = result.AccessCode ?? "";
                if (!string.IsNullOrWhiteSpace(AccessCode))
                {
                    App.BugCredentials?.Add(AccessCode, submitTitle, result.Id);
                    LoadRowsFromLocal();
                    _resultsLoaded = false;
                    _ = RefreshResultsGuardedAsync(silent: true);
                }
                Ui.Info("提交完成", "感谢你提供错误信息！");
                //By leewheel 20261230 提交成功后清空表单（老大要求）：QQ/标题/详细描述/截图全部清掉，
                // 避免连续提交时把上一条的内容带过去；结果列表保留，凭证不丢。
                ResetInputs();
            }
            else Ui.Info("打包完成", "已经生成 zip：" + result.ZipPath + "\n可以手动发给管理员。");
        }
        else if (result.ServerUnavailable)
        {
            //By leewheel 20261230 接收服务器连不上：弹窗只显示固定提示，
            // 不暴露服务器/端口/异常/zip 路径，也不附诊断信息（版本/安装目录）
            Notify("提交失败", "err");
            Ui.ErrorPlain("提交失败", BugReportService.ServerFaultText);
        }
        else
        {
            //服务器在线，只是内容被拒（4xx）：显示服务端业务提示，绝不弹「服务器故障」
            Notify("提交失败", "err");
            Ui.ErrorPlain("提交失败", result.Message);
        }
    });
}