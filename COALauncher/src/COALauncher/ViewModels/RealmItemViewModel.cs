using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Input;
using COALauncher.Core;
using COALauncher.Services;

namespace COALauncher.ViewModels;

//By leewheel 20261214 单个国度：状态、机器人数量、内存、启停、备份/恢复/重置
public sealed class RealmItemViewModel : ObservableObject
{
    private readonly AppServices _app;
    private readonly Ui _ui;
    private readonly PageViewModel _page;
    private readonly Func<string, Task> _editCardAsync;
    private readonly Func<Task> _onChangedAsync;

    public RealmItemViewModel(AppServices app, Ui ui, PageViewModel page, RealmInfo realm, Func<string, Task> editCardAsync = null, Func<Task> onChangedAsync = null)
    {
        _app = app;
        _ui = ui;
        _page = page;
        _editCardAsync = editCardAsync;
        _onChangedAsync = onChangedAsync;
        Key = realm.Key;
        Name = realm.Name;
        ModeName = realm.ModeName;
        Id = realm.Id;
        WorldPort = realm.WorldPort;
        RaPort = realm.RaPort;
        _autostart = realm.Autostart;
        _disabled = realm.Disabled;
        _state = realm.State;
        _bots = realm.Bots;
        _memory = realm.MemoryBytes;

        StartCommand = new AsyncCommand(StartAsync, () => CanStart, ex => _ui.Error("启动国度失败", ex.Message));
        StopCommand = new AsyncCommand(StopAsync, () => CanStop, ex => _ui.Error("停止国度失败", ex.Message));
        BackupCommand = new AsyncCommand(BackupAsync, () => !IsBusy, ex => _ui.Error("备份失败", ex.Message));
        RestoreCommand = new AsyncCommand(RestoreAsync, () => !IsBusy, ex => _ui.Error("恢复失败", ex.Message));
        ResetCommand = new AsyncCommand(ResetAsync, () => CanStart, ex => _ui.Error("重置失败", ex.Message));
        //By leewheel 20261224 关闭/启用国度走原版完整业务（停服+移出/放回服务器列表），不再是只改 json 的假开关
        ToggleDisableCommand = new AsyncCommand(ToggleDisableAsync, () => !IsBusy, ex => _ui.Error("切换国度启用状态失败", ex.Message));
        EditCardCommand = new AsyncCommand(() => _editCardAsync?.Invoke(Key) ?? Task.CompletedTask, () => _editCardAsync != null, ex => _ui.Error("编辑卡片外观失败", ex.Message));
        OpenLogsCommand = new RelayCommand(() => _ui.OpenFolder(Path.Combine(_app.Paths.ServerDir, "Royaumes", Key, "Logs")));
        OpenFolderCommand = new RelayCommand(() => _ui.OpenFolder(Path.Combine(_app.Paths.ServerDir, "Royaumes", Key)));
    }

    public string Key { get; }
    public string Name { get; private set; }
    public string ModeName { get; }
    public int Id { get; }
    public int WorldPort { get; }
    public int RaPort { get; }

    public string PortText => $"世界 {WorldPort} · RA {RaPort}";
    public string BotsText => _bots > 0 ? $"{_bots} 机器人" : "";
    public string MemoryText => _memory > 0 ? $"{_memory / 1048576.0:0} MB" : "";
    public string MemoryNeed => $"预计需要 {RealmService.MemoryNeededMb(_bots) / 1024.0:0.0} GB 内存";

    private string _state;
    public string State
    {
        get => _state;
        private set
        {
            if (!Set(ref _state, value)) return;
            OnPropertyChanged(nameof(CanStart));
            OnPropertyChanged(nameof(CanStop));
            OnPropertyChanged(nameof(StateHint));
            CommandManager.InvalidateRequerySuggested();
        }
    }

    public string StateHint => _disabled ? "已关闭" : State switch
    {
        "running" => "运行中",
        "starting" => "启动中",
        "foreign" => "端口被占用",
        _ => "已停止",
    };

    public bool CanStart => !_disabled && State is "stopped";
    public bool CanStop => State is "running" or "starting";

    private bool _autostart;
    public bool Autostart
    {
        get => _autostart;
        set
        {
            if (!Set(ref _autostart, value)) return;
            _ = SaveOptionsAsync();
        }
    }

    private bool _disabled;
    public bool Disabled
    {
        get => _disabled;
        private set
        {
            if (!Set(ref _disabled, value)) return;
            OnPropertyChanged(nameof(StateHint));
            OnPropertyChanged(nameof(CanStart));
            OnPropertyChanged(nameof(DisableButtonText));
            CommandManager.InvalidateRequerySuggested();
        }
    }

    public string DisableButtonText => Disabled ? "启用国度" : "关闭国度";

    private bool _ecoOn;
    public bool EcoOn
    {
        get => _ecoOn;
        set
        {
            if (!Set(ref _ecoOn, value)) return;
            if (_suppressEcoSave) return;
            _ = SaveEcoAsync(value);
        }
    }

    private bool _suppressEcoSave;
    //By leewheel 20261230 直接展示确认、等待和失败状态，不用复选框颜色推断是否生效。
    private string _ecoDetail = "";
    public string EcoDetail { get => _ecoDetail; private set => Set(ref _ecoDetail, value); }
    //End By leewheel

    public void SyncEco(EcoRealmStatus status)
    {
        if (status == null) return;
        _suppressEcoSave = true;
        //By leewheel 20261230 按运行回执刷新卡片文案。
        try { EcoOn = status.On; EcoDetail = status.Detail; }
        //End By leewheel
        finally { _suppressEcoSave = false; }
    }

    private async Task SaveEcoAsync(bool on)
    {
        try
        {
            await _app.Eco.SetEnabledAsync(Key, on);
            //By leewheel 20261230 提示只确认已保存，不提前承诺运行态已切换。
            var st = _app.Eco.StatusOf(Key);
            SyncEco(st);
            _ui.Toast($"「{Name}」已保存{(on ? "开启" : "关闭")}自动省电。{st.Detail}", "info");
            //End By leewheel
        }
        catch (Exception ex)
        {
            _ui.Error("保存省电模式失败", ex.Message);
            SyncEco(_app.Eco.StatusOf(Key));
        }
    }

    private int _bots;
    public int Bots { get => _bots; private set { if (Set(ref _bots, value)) { OnPropertyChanged(nameof(BotsText)); OnPropertyChanged(nameof(MemoryNeed)); } } }

    private long _memory;
    public long Memory { get => _memory; private set { if (Set(ref _memory, value)) OnPropertyChanged(nameof(MemoryText)); } }

    private bool _busy;
    public bool IsBusy { get => _busy; private set => Set(ref _busy, value); }

    public ICommand StartCommand { get; }
    public ICommand StopCommand { get; }
    public ICommand BackupCommand { get; }
    public ICommand RestoreCommand { get; }
    public ICommand ResetCommand { get; }
    public ICommand ToggleDisableCommand { get; }
    public ICommand EditCardCommand { get; }
    public ICommand OpenLogsCommand { get; }
    public ICommand OpenFolderCommand { get; }

    public void Update(RealmInfo realm)
    {
        if (realm == null) return;
        Name = realm.Name;
        OnPropertyChanged(nameof(Name));
        if (!IsBusy) State = realm.State;
        Bots = realm.Bots;
        Memory = realm.MemoryBytes;
        if (_autostart != realm.Autostart) { _autostart = realm.Autostart; OnPropertyChanged(nameof(Autostart)); }
        if (_disabled != realm.Disabled) { _disabled = realm.Disabled; OnPropertyChanged(nameof(Disabled)); }
    }

    private async Task SaveOptionsAsync()
    {
        try
        {
            await _app.Realms.SetOptionsAsync(Key, autostart: Autostart);
        }
        catch (Exception ex)
        {
            _ui.Error("保存国度设置失败", ex.Message);
        }
    }

    private Task StartAsync() => _page.RunAsync($"正在启动国度 {Name}…（首次会同步配置，可能要几分钟）", async () =>
    {
        var progress = new Progress<string>(m => _ui.Toast(m, "info"));
        await _app.Realms.StartAsync(Key, progress);
        State = "running";
        _ui.Toast($"国度 {Name} 已就绪", "ok");
    });

    private Task StopAsync() => _page.RunAsync($"正在停止国度 {Name}…", async () =>
    {
        await _app.Realms.StopAsync(Key);
        State = "stopped";
        _ui.Toast($"国度 {Name} 已停止", "info");
    });

    private Task BackupAsync() => _page.RunAsync($"正在备份国度 {Name}…", async () =>
    {
        var progress = new Progress<string>(m => _ui.Toast(m, "info"));
        var entry = await _app.Realms.BackupAsync(Key, progress);
        _ui.Toast($"备份完成：{entry.Name}（{entry.Size / 1048576.0:0.0} MB）", "ok");
    });

    private Task RestoreAsync() => _page.RunAsync("正在恢复国度备份…", async () =>
    {
        var backups = _app.Realms.ListBackups(Key);
        if (backups.Count == 0) { _ui.Info("没有备份", "这个国度还没有备份文件。"); return; }
        //By leewheel 20261224 列表直接点选备份（不再要求手打文件名）
        if (!_ui.TryPickFromList("恢复国度备份", backups, out var chosen,
            b => $"{b.Name}（{b.Size / 1048576.0:0.0} MB）",
            b => "点选这一份进行恢复；恢复前建议先停掉该国度世界服", "恢复这份备份")) return;
        if (!_ui.Confirm("确认恢复", $"恢复 {chosen.Name} 会覆盖国度 {Name} 的角色库。继续？")) return;
        await _app.Realms.RestoreAsync(Key, chosen.Path);
        _ui.Toast("备份已恢复", "ok");
    });

    private Task ResetAsync() => _page.RunAsync($"正在重置国度 {Name}…", async () =>
    {
        var typed = _ui.Prompt("重置国度世界", $"这会清空 {Name} 的所有角色（机器人和玩家），只保留世界设置。\n确认请一字不差地输入国度名字：", "");
        if (string.IsNullOrWhiteSpace(typed)) return;
        await _app.Realms.ResetAsync(Key, typed);
        _ui.Toast($"国度 {Name} 已重置", "ok");
    });

    //By leewheel 20261224 原版 setDisabled：关闭会停服并移出游戏服务器列表（保留一切数据），启用重新放回列表
    private Task ToggleDisableAsync()
    {
        var turningOff = !Disabled;
        if (turningOff && !_ui.Confirm($"关闭国度「{Name}」？",
            $"关闭后会先停止「{Name}」的世界服，并把它从游戏服务器列表里移除。\n\n它的角色、机器人和设置全部保留，不会删除任何文件；以后随时可以重新启用。\n\n确定关闭吗？"))
            return Task.CompletedTask;
        return _page.RunAsync(turningOff ? $"正在关闭国度 {Name}…" : $"正在启用国度 {Name}…", async () =>
        {
            var msg = await _app.Realms.SetDisabledAsync(Key, turningOff);
            Disabled = turningOff;
            if (turningOff) State = "stopped";
            _ui.Toast(msg, "ok");
            if (_onChangedAsync != null) await _onChangedAsync();
        });
    }
}