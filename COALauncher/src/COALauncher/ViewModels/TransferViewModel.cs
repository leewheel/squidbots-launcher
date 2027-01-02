using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using COALauncher.Core;
using COALauncher.Services;

namespace COALauncher.ViewModels;

//By leewheel 20261214 转服里的单个角色勾选项
public sealed class TransferCharItem : ObservableObject
{
    private bool _picked;
    public int Guid { get; set; }
    public string Name { get; set; } = "";
    public int Level { get; set; }
    public string Meta => $"等级 {Level} · {Money} 金币";
    public long MoneyValue { get; set; }
    public string Money => (MoneyValue / 10000.0).ToString("F2");
    public string RealmKey { get; set; } = "";
    public event Action<TransferCharItem> Changed;
    public bool Picked
    {
        get => _picked;
        set { if (Set(ref _picked, value)) Changed?.Invoke(this); }
    }
    public string Initial => string.IsNullOrEmpty(Name) ? "?" : Name[..1].ToUpperInvariant();
}

public sealed class TransferGroupItem
{
    public string Key { get; set; } = "";
    public string Title { get; set; } = "";
    public bool Available { get; set; }
    public ObservableCollection<TransferCharItem> Characters { get; } = new();
    public string Header => $"{Title}  ·  {Characters.Count} 个角色";
    public bool HasChars => Characters.Count > 0;
}

public sealed class TransferBackupItem
{
    public TransferBackup Data { get; set; }
    public string Title => Data.Title;
    public string Route => Data.Route;
    public string When => Data.CreatedAt.ToString("yyyy-MM-dd HH:mm");
    public string SizeText => $"{(Data.Size / 1024.0):F0} KB";
    public string File => Data.File;
}

//By leewheel 20270103 bug_357 角色存档导入可选目标国度（默认主服），导出国度由角色所在库自动识别
public sealed class PdumpRealmOption
{
    public string Key { get; set; } = "";
    public string Title { get; set; } = "";
}
//End By leewheel

//By leewheel 20261214 角色转服页：填账号 → 列角色 → 勾选 → 选目标国度 → 转服（自动备份，可恢复）
public sealed class TransferViewModel : PageViewModel
{
    private readonly RealmService _realms;
    private readonly TransferService _transfer;
    private readonly PdumpService _pdump;

    private string _account = "";
    private string _line = "";
    private string _exportName = "";
    private string _pdumpLine = "填角色名点「导出存档」；导入时选 .sql 文件，角色会落到上面填的账号名下。";
    private bool _busy;
    private bool _listed;
    private string _targetKey = "";
    private TransferRealm _selectedTarget;
    private string _pickHint = "请先填写游戏账号，再点「列出所有角色」。";

    //By leewheel 20270103 bug_357 存档导入目标国度下拉：主服 + 已创建的国度
    private PdumpRealmOption _selectedPdumpRealm;
    public ObservableCollection<PdumpRealmOption> PdumpRealms { get; } = new();
    public PdumpRealmOption SelectedPdumpRealm
    {
        get => _selectedPdumpRealm;
        set => Set(ref _selectedPdumpRealm, value);
    }
    //End By leewheel

    public TransferViewModel(RealmService realms, AppServices app, Ui ui) : base(app, ui)
    {
        _realms = realms;
        _transfer = new TransferService(realms);
        _pdump = app.Pdump;
        //By leewheel 20270103 bug_357 存档导入列表：TransferService.RealmList 已按主服在前、各国度在后排好
        foreach (var realm in TransferService.RealmList)
            PdumpRealms.Add(new PdumpRealmOption { Key = realm.Key, Title = realm.Title });
        SelectedPdumpRealm = PdumpRealms.FirstOrDefault();
        //End By leewheel
        ListCommand = new AsyncCommand(_ => ListAsync());
        RunCommand = new AsyncCommand(_ => RunAsync(), _ => CanRun);
        BackCommand = new RelayCommand(_ => Reset());
        RestoreCommand = new AsyncCommand(p => RestoreAsync(p as TransferBackupItem));
        RefreshBackupsCommand = new RelayCommand(_ => LoadBackups());
        ToggleBackupsCommand = new RelayCommand(_ => { ShowBackups = !ShowBackups; if (ShowBackups) LoadBackups(); });
        //By leewheel 20261214 角色存档导出/导入（原版 charsDialog / charsExport / charsImport）
        ExportCommand = new AsyncCommand(_ => ExportAsync());
        ImportCommand = new AsyncCommand(_ => ImportAsync());
        OpenPdumpCommand = new RelayCommand(_ => OpenPdumpFolder());
        LoadBackups();
    }

    public ObservableCollection<TransferGroupItem> Groups { get; } = new();
    public ObservableCollection<TransferBackupItem> Backups { get; } = new();
    public ObservableCollection<TransferRealm> Targets { get; } = new();
    public AsyncCommand ListCommand { get; }
    public AsyncCommand RunCommand { get; }
    public AsyncCommand RestoreCommand { get; }
    public RelayCommand BackCommand { get; }
    public RelayCommand RefreshBackupsCommand { get; }
    public RelayCommand ToggleBackupsCommand { get; }
    public AsyncCommand ExportCommand { get; }
    public AsyncCommand ImportCommand { get; }
    public RelayCommand OpenPdumpCommand { get; }

    public string ExportName { get => _exportName; set => Set(ref _exportName, value); }
    public string PdumpLine { get => _pdumpLine; set => Set(ref _pdumpLine, value); }

    public string Account { get => _account; set => Set(ref _account, value); }
    public string Line { get => _line; set => Set(ref _line, value); }
    public bool Busy { get => _busy; set { if (Set(ref _busy, value)) { Raise(nameof(CanRun)); RunCommand.RaiseCanExecuteChanged(); } } }
    public bool Listed { get => _listed; set => Set(ref _listed, value); }
    public string PickHint { get => _pickHint; set => Set(ref _pickHint, value); }

    private bool _showBackups;
    public bool ShowBackups { get => _showBackups; set => Set(ref _showBackups, value); }

    public TransferRealm SelectedTarget
    {
        get => _selectedTarget;
        set
        {
            if (!Set(ref _selectedTarget, value)) return;
            TargetKey = value?.Key ?? "";
        }
    }

    public string TargetKey
    {
        get => _targetKey;
        set { if (Set(ref _targetKey, value)) { Raise(nameof(CanRun)); RunCommand.RaiseCanExecuteChanged(); UpdateHint(); } }
    }

    private int PickedCount => Groups.SelectMany(g => g.Characters).Count(c => c.Picked);
    private string PickedFrom => Groups.FirstOrDefault(g => g.Characters.Any(c => c.Picked))?.Key ?? "";

    public bool CanRun => PickedCount > 0 && !string.IsNullOrEmpty(TargetKey) && TargetKey != PickedFrom && !Busy;

    private void UpdateHint()
    {
        var count = PickedCount;
        var from = PickedFrom;

        //By leewheel 20261214 目标国度只列「有角色且不是来源国度」的国度，避免选到同源
        var usable = TransferService.RealmList.Where(r => r.Key != from && Groups.Any(g => g.Key == r.Key && g.Available)).ToList();
        var keep = TargetKey;
        Targets.Clear();
        foreach (var realm in usable) Targets.Add(realm);
        if (!usable.Any(r => r.Key == keep)) TargetKey = "";
        SelectedTarget = usable.FirstOrDefault(r => r.Key == TargetKey);

        if (count == 0) { PickHint = "请先勾选要转服的角色（只能选【同一个国度】的角色）。"; return; }
        PickHint = $"已选 {count} 个角色，来自 {TransferService.TitleOf(from)}，将转到 {(string.IsNullOrEmpty(TargetKey) ? "（请选目标国度）" : TransferService.TitleOf(TargetKey))}。";
    }

    private void Reset()
    {
        Account = "";
        Listed = false;
        Line = "";
        Groups.Clear();
        Targets.Clear();
        TargetKey = "";
        PickHint = "请先填写游戏账号，再点「列出所有角色」。";
    }

    private async Task ListAsync()
    {
        Busy = true;
        Line = "正在查询账号…";
        try
        {
            var (account, _, groups) = await _transfer.ListAccountAsync(Account);
            Account = account;
            Groups.Clear();
            foreach (var group in groups)
            {
                var item = new TransferGroupItem { Key = group.Key, Title = group.Title, Available = group.Available };
                foreach (var character in group.Characters)
                {
                    var row = new TransferCharItem
                    {
                        Guid = character.Guid, Name = character.Name, Level = character.Level,
                        MoneyValue = character.Money, RealmKey = group.Key,
                    };
                    row.Changed += _ => { UpdateHint(); Raise(nameof(CanRun)); RunCommand.RaiseCanExecuteChanged(); };
                    item.Characters.Add(row);
                }
                Groups.Add(item);
            }
            Listed = true;
            var total = Groups.Sum(g => g.Characters.Count);
            Line = total == 0 ? $"账号 {account} 在任何一个国度都还没有角色。" : $"账号 {account} 共 {total} 个角色。";
        }
        catch (Exception ex)
        {
            Line = ex.Message;
        }
        finally
        {
            Busy = false;
            UpdateHint();
        }
    }

    private async Task RunAsync()
    {
        var count = PickedCount;
        var from = PickedFrom;
        if (count == 0 || string.IsNullOrEmpty(TargetKey)) return;

        Busy = true;
        Line = "正在检查国度状态…";
        try
        {
            // 源与目标国度都必须停止：世界服正在加载角色时改库会弄坏数据
            var running = (await _realms.ListAsync())
                .Where(r => (r.Key == from || r.Key == TargetKey) && r.State != "stopped")
                .Select(r => TransferService.TitleOf(r.Key)).ToList();
            if (running.Count > 0)
                throw new InvalidOperationException($"转服要求源与目标国度都已停止服务：请先停掉 {string.Join("、", running)}，再转服。");

            var guids = Groups.SelectMany(g => g.Characters).Where(c => c.Picked).Select(c => c.Guid).ToList();
            Line = $"正在转服 {count} 个角色…";
            var (moved, _) = await _transfer.RunAsync(Account, from, TargetKey, guids, text => Line = text);
            Line = $"转服完成：{string.Join("、", moved)} 已转到 {TransferService.TitleOf(TargetKey)}。备份已保存在 Backups\\transfers。";
            LoadBackups();
            await ListAsync();
        }
        catch (Exception ex)
        {
            Line = ex.Message;
        }
        finally
        {
            Busy = false;
        }
    }

    //By leewheel 20261214 导出：世界服 pdump 写盘 → 归到 Backups\pdump
    private async Task ExportAsync()
    {
        if (Busy) return;
        Busy = true;
        try
        {
            var file = await _pdump.ExportAsync(ExportName, text => PdumpLine = text);
            PdumpLine = $"已导出到 {file}";
        }
        catch (Exception ex)
        {
            PdumpLine = ex.Message;
        }
        finally
        {
            Busy = false;
        }
    }

    //By leewheel 20261214 导入：选 .sql，角色落到上面填的账号名下
    private async Task ImportAsync()
    {
        if (Busy) return;
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "选择角色存档（.sql）",
            Filter = "角色存档 (*.sql)|*.sql|所有文件 (*.*)|*.*",
            InitialDirectory = _pdump.Folder,
            CheckFileExists = true,
        };
        if (dialog.ShowDialog() != true) return;

        Busy = true;
        PdumpLine = "正在把角色导入世界服…";
        try
        {
            //By leewheel 20270103 bug_357 导入按所选国度落库（原实现固定主服）
            var realmKey = SelectedPdumpRealm?.Key ?? "";
            var login = await _pdump.ImportAsync(Account, dialog.FileName, realmKey);
            var realmTitle = string.IsNullOrEmpty(realmKey) || realmKey == "coa" ? "主服" : TransferService.TitleOf(realmKey);
            //End By leewheel
            PdumpLine = $"导入完成：{System.IO.Path.GetFileName(dialog.FileName)} 已落到{realmTitle}账号 {login}，登录游戏就能看到。";
            await ListAsync();
        }
        catch (Exception ex)
        {
            PdumpLine = ex.Message;
        }
        finally
        {
            Busy = false;
        }
    }

    private void OpenPdumpFolder()
    {
        try
        {
            System.IO.Directory.CreateDirectory(_pdump.Folder);
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", $"\"{_pdump.Folder}\"") { UseShellExecute = true });
            PdumpLine = $"已打开存档目录（现有 {_pdump.Count()} 个 .sql）。";
        }
        catch (Exception ex)
        {
            PdumpLine = ex.Message;
        }
    }

    private void LoadBackups()
    {
        Backups.Clear();
        foreach (var item in _transfer.ListBackups()) Backups.Add(new TransferBackupItem { Data = item });
    }

    private async Task RestoreAsync(TransferBackupItem item)
    {
        if (item == null || Busy) return;
        Busy = true;
        Line = "正在把角色导回原国度…";
        try
        {
            if (!string.IsNullOrEmpty(item.Data.From))
            {
                var running = (await _realms.ListAsync()).Where(r => r.Key == item.Data.From && r.State != "stopped").ToList();
                if (running.Count > 0)
                    throw new InvalidOperationException($"恢复要求 {TransferService.TitleOf(item.Data.From)} 停止服务，请先在「国度」页停掉它。");
            }
            await _transfer.RestoreAsync(item.File);
            Line = "恢复完成：角色已回到原国度。";
        }
        catch (Exception ex)
        {
            Line = ex.Message;
        }
        finally
        {
            Busy = false;
        }
    }
}