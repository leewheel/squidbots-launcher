using System;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Input;
using COALauncher.Core;
using COALauncher.Services;
using COALauncher.Services.Mpq;

namespace COALauncher.ViewModels;

//By leewheel 20261214 资源页（MPQ）：用内置 StormLib 直接读写客户端补丁档
// 比原来调 mpqtool.exe 多了：内容相同跳过、清单自动登记、重排归档、整档校验、DBC 双发布
public sealed class MpqViewModel : PageViewModel
{
    private readonly MainViewModel _main;

    public MpqViewModel(AppServices app, Ui ui, MainViewModel main) : base(app, ui)
    {
        _main = main;

        RefreshCommand = new AsyncCommand(RefreshAsync, () => !IsBusy);
        OpenArchiveCommand = new AsyncCommand(OpenArchiveAsync, () => SelectedArchive != null && !IsBusy, ex => Ui.Error("读取出错", ex.Message));
        CreateArchiveCommand = new AsyncCommand(CreateArchiveAsync, () => !IsBusy, ex => Ui.Error("新建失败", ex.Message));
        InjectFilesCommand = new AsyncCommand(InjectFilesAsync, () => SelectedArchive != null && !IsBusy, ex => Ui.Error("注入失败", ex.Message));
        InjectFolderCommand = new AsyncCommand(InjectFolderAsync, () => SelectedArchive != null && !IsBusy, ex => Ui.Error("注入失败", ex.Message));
        PublishDbcCommand = new AsyncCommand(PublishDbcAsync, () => SelectedArchive != null && !IsBusy, ex => Ui.Error("DBC 发布失败", ex.Message));
        ExtractCommand = new AsyncCommand(ExtractAsync, () => SelectedArchive != null && SelectedEntry != null && !IsBusy, ex => Ui.Error("提取失败", ex.Message));
        DeleteEntryCommand = new AsyncCommand(DeleteEntryAsync, () => SelectedArchive != null && SelectedEntry != null && !IsBusy, ex => Ui.Error("删除失败", ex.Message));
        CompactCommand = new AsyncCommand(CompactAsync, () => SelectedArchive != null && !IsBusy, ex => Ui.Error("重排失败", ex.Message));
        VerifyCommand = new AsyncCommand(VerifyAsync, () => SelectedArchive != null && !IsBusy, ex => Ui.Error("校验失败", ex.Message));
        RebuildListfileCommand = new AsyncCommand(RebuildListfileAsync, () => SelectedArchive != null && !IsBusy, ex => Ui.Error("重建清单失败", ex.Message));
        OpenDataFolderCommand = new RelayCommand(() => Ui.OpenFolder(App.Mpq?.DataDir ?? ""));

        _ = RefreshAsync();
        if (!string.IsNullOrEmpty(App.MpqError))
            Messages.Add("警告：MPQ 组件不可用 —— " + App.MpqError);
    }

    public ObservableCollection<ArchiveItemViewModel> Archives { get; } = new();
    public ObservableCollection<MpqEntry> Entries { get; } = new();
    public ObservableCollection<string> Messages { get; } = new();

    private ArchiveItemViewModel _selectedArchive;
    public ArchiveItemViewModel SelectedArchive
    {
        get => _selectedArchive;
        set
        {
            if (!Set(ref _selectedArchive, value)) return;
            OnPropertyChanged(nameof(TargetText));
            OnPropertyChanged(nameof(HasArchive));
            Entries.Clear();
            SelectedEntry = null;
            CommandManager.InvalidateRequerySuggested();
        }
    }

    public bool HasArchive => SelectedArchive != null;

    public string TargetText => SelectedArchive == null ? "还没有选择补丁档" : SelectedArchive.Path;

    private MpqEntry _selectedEntry;
    public MpqEntry SelectedEntry
    {
        get => _selectedEntry;
        set { if (Set(ref _selectedEntry, value)) CommandManager.InvalidateRequerySuggested(); }
    }

    private string _filter = "";
    public string Filter
    {
        get => _filter;
        set { if (Set(ref _filter, value)) ApplyFilter(); }
    }

    private bool _compress = true;
    public bool Compress { get => _compress; set => Set(ref _compress, value); }

    private bool _registerListfile = true;
    public bool RegisterListfile { get => _registerListfile; set => Set(ref _registerListfile, value); }

    private string _prefix = "";
    public string Prefix { get => _prefix; set => Set(ref _prefix, value); }

    private double _progress;
    public double Progress { get => _progress; private set => Set(ref _progress, value); }

    private string _stage = "";
    public string Stage { get => _stage; private set => Set(ref _stage, value); }

    private string _archiveInfo = "选择左边的补丁档，右边会列出里面的文件。";
    public string ArchiveInfo { get => _archiveInfo; private set => Set(ref _archiveInfo, value); }

    public ICommand RefreshCommand { get; }
    public ICommand OpenArchiveCommand { get; }
    public ICommand CreateArchiveCommand { get; }
    public ICommand InjectFilesCommand { get; }
    public ICommand InjectFolderCommand { get; }
    public ICommand PublishDbcCommand { get; }
    public ICommand ExtractCommand { get; }
    public ICommand DeleteEntryCommand { get; }
    public ICommand CompactCommand { get; }
    public ICommand VerifyCommand { get; }
    public ICommand RebuildListfileCommand { get; }
    public ICommand OpenDataFolderCommand { get; }

    private List<MpqEntry> _allEntries = new();

    private void ApplyFilter()
    {
        Entries.Clear();
        var keyword = (Filter ?? "").Trim();
        foreach (var entry in _allEntries.Where(e => keyword.Length == 0 || e.Name.Contains(keyword, StringComparison.OrdinalIgnoreCase)))
            Entries.Add(entry);
    }

    public Task RefreshAsync() => RunAsync("正在扫描客户端补丁档…", async () =>
    {
        if (App.Mpq == null) throw new InvalidOperationException("MPQ 组件不可用：" + App.MpqError);
        var list = await Task.Run(() => App.Mpq.FindArchives());
        var keep = SelectedArchive?.Path;
        Archives.Clear();
        //By leewheel 20261214 刷新时只读文件系统信息，不再逐个打开档：有的补丁档打开要 30 秒以上，
        // 全量 Inspect 会让页面几十秒没反应。条目数/扇区等详细数据在选中那一个档时再读（并且有缓存）。
        foreach (var archive in list) Archives.Add(new ArchiveItemViewModel(archive));
        SelectedArchive = Archives.FirstOrDefault(a => string.Equals(a.Path, keep, StringComparison.OrdinalIgnoreCase))
                          ?? Archives.FirstOrDefault(a => a.Name.StartsWith("patch-ZZN", StringComparison.OrdinalIgnoreCase))
                          ?? Archives.FirstOrDefault();
        if (Archives.Count == 0)
        {
            ArchiveInfo = "客户端 Data 下没有找到 .mpq。检查「设置」里的客户端目录对不对。";
        }
        else
        {
            await LoadArchiveAsync();
        }
    });

    /// <summary>读取当前选中档的条目（内部用，不经过 RunAsync 的忙碌判断）。</summary>
    public async Task LoadArchiveAsync()
    {
        var archive = SelectedArchive;
        if (archive == null || App.Mpq == null) return;
        try
        {
            _allEntries = await Task.Run(() => App.Mpq.Entries(archive.Path));
            ApplyFilter();
            var info = await Task.Run(() => App.Mpq.Inspect(archive.Path));
            archive.Apply(info);
            ArchiveInfo = $"{info.Name}：{info.Files} 个文件，{info.Bytes / 1048576.0:0.0} MB，扇区 {info.Sector}，" +
                          $"最后修改 {info.Modified:yyyy-MM-dd HH:mm}" + (string.IsNullOrEmpty(info.Error) ? "" : "（读取失败：" + info.Error + "）");
            if (!string.IsNullOrEmpty(info.Error)) Messages.Add("读取失败：" + info.Error);
        }
        catch (Exception ex)
        {
            ArchiveInfo = "读取失败：" + ex.Message;
            Messages.Add($"{archive.Name} 读取失败：{ex.Message}");
        }
    }

    private Task OpenArchiveAsync() => RunAsync("正在读取补丁档清单…", LoadArchiveAsync);

    private Task CreateArchiveAsync() => RunAsync("正在新建补丁档…", async () =>
    {
        if (App.Mpq == null) throw new InvalidOperationException("MPQ 组件不可用：" + App.MpqError);
        var name = Ui.Prompt("新建补丁档", "文件名（例如 patch-ZZP.mpq，字母越大越后加载）：", "patch-ZZP.mpq");
        if (string.IsNullOrWhiteSpace(name)) return;
        if (!name.EndsWith(".mpq", StringComparison.OrdinalIgnoreCase)) name += ".mpq";
        var path = Path.Combine(App.Mpq.DataDir, Path.GetFileName(name));
        await Task.Run(() => App.Mpq.CreateArchive(path));
        Messages.Add("已新建：" + path);
        await RefreshAsync();
        SelectedArchive = Archives.FirstOrDefault(a => string.Equals(a.Path, path, StringComparison.OrdinalIgnoreCase));
    });

    private Task InjectFilesAsync() => RunAsync("正在注入文件…", async () =>
    {
        var archive = SelectedArchive;
        if (archive == null || App.Mpq == null) return;
        var file = Ui.PickFile("选择要注入的文件", "所有文件|*.*");
        if (string.IsNullOrWhiteSpace(file)) return;

        var defaultName = string.IsNullOrWhiteSpace(Prefix)
            ? Path.GetFileName(file)
            : Prefix.TrimEnd('\\', '/') + "\\" + Path.GetFileName(file);
        var arcName = Ui.Prompt("注入到补丁档", "在档里的路径（例如 DBFilesClient\\Spell.dbc）：", defaultName);
        if (string.IsNullOrWhiteSpace(arcName)) return;

        var progress = MakeProgress("注入");
        var report = await Task.Run(() => App.Mpq.InjectFiles(archive.Path, new[] { new InjectItem { DiskFile = file, ArchiveName = arcName } },
            Compress, RegisterListfile, progress));
        Report(report);
        await LoadArchiveAsync();
    });

    private Task InjectFolderAsync() => RunAsync("正在注入整个文件夹…", async () =>
    {
        var archive = SelectedArchive;
        if (archive == null || App.Mpq == null) return;
        var dir = Ui.PickFolder("选择要注入的文件夹", App.Paths.ClientDir);
        if (string.IsNullOrWhiteSpace(dir)) return;
        var prefix = Ui.Prompt("注入到补丁档", $"文件夹内容会装到哪个前缀下？（留空表示按原样平铺，例如填 Interface\\AddOns\\MyAddon）", Prefix);
        if (prefix == null) return;

        var items = await Task.Run(() => App.Mpq.CollectDirectory(dir, prefix));
        if (items.Count == 0) { Ui.Info("没有文件", "这个文件夹是空的。"); return; }
        if (!Ui.Confirm("确认注入", $"会把 {items.Count} 个文件装进 {archive.Name}（{(Compress ? "压缩" : "不压缩")}）。继续？")) return;

        var progress = MakeProgress("注入文件夹");
        var report = await Task.Run(() => App.Mpq.InjectFiles(archive.Path, items, Compress, RegisterListfile, progress));
        Report(report);
        await LoadArchiveAsync();
    });

    private Task PublishDbcAsync() => RunAsync("正在发布 DBC…", async () =>
    {
        var archive = SelectedArchive;
        if (archive == null || App.Mpq == null) return;
        var file = Ui.PickFile("选择要发布的 DBC", "DBC 表|*.dbc|所有文件|*.*");
        if (string.IsNullOrWhiteSpace(file)) return;
        if (!Ui.Confirm("DBC 双发布", $"会把 {Path.GetFileName(file)} 同时注入 {archive.Name} 的 DBFilesClient 目录，\n并复制到服务端的 dbc 目录（客户端和服务端必须一致）。继续？")) return;

        var progress = MakeProgress("DBC");
        var report = await Task.Run(() => App.Mpq.PublishDbcAsync(file, archive.Path, Compress, RegisterListfile, progress));
        Report(report);
        await LoadArchiveAsync();
        _main.RefreshFoldersCommand.Execute(null);
    });

    private Task ExtractAsync() => RunAsync("正在提取…", async () =>
    {
        var archive = SelectedArchive;
        var entry = SelectedEntry;
        if (archive == null || entry == null || App.Mpq == null) return;
        var target = Ui.Prompt("提取到文件", "另存为（包含完整路径）：",
            Path.Combine(App.Paths.DataDir, "extract", Path.GetFileName(entry.Name)));
        if (string.IsNullOrWhiteSpace(target)) return;
        Directory.CreateDirectory(Path.GetDirectoryName(target));
        await Task.Run(() => App.Mpq.Extract(archive.Path, entry.Name, target));
        Messages.Add("已提取：" + target);
        Ui.Toast("已提取到 " + target, "ok");
    });

    private Task DeleteEntryAsync() => RunAsync("正在删除条目…", async () =>
    {
        var archive = SelectedArchive;
        var entry = SelectedEntry;
        if (archive == null || entry == null || App.Mpq == null) return;
        if (!Ui.Confirm("删除条目", $"从 {archive.Name} 里删除 {entry.Name}？\n（档里会留下删除标记，客户端就读不到旧版了）")) return;
        await Task.Run(() => App.Mpq.Remove(archive.Path, new[] { entry.Name }));
        Messages.Add("已删除：" + entry.Name);
        await LoadArchiveAsync();
    });

    private Task CompactAsync() => RunAsync("正在重排补丁档（compact）…", async () =>
    {
        var archive = SelectedArchive;
        if (archive == null || App.Mpq == null) return;
        var before = archive.Bytes;
        var progress = new Progress<string>(m => Stage = m);
        await Task.Run(() => App.Mpq.Compact(archive.Path, progress));
        await LoadArchiveAsync();
        Ui.Toast($"重排完成：{before / 1048576.0:0.0} MB → {archive.Bytes / 1048576.0:0.0} MB", "ok");
    });

    private Task VerifyAsync() => RunAsync("正在校验补丁档…", async () =>
    {
        var archive = SelectedArchive;
        if (archive == null || App.Mpq == null) return;
        var (code, text) = await Task.Run(() => App.Mpq.Verify(archive.Path));
        Messages.Add($"{archive.Name} 校验：{text}（0x{code:X8}）");
        if (code == 0) Ui.Toast(archive.Name + " 校验通过", "ok");
        else Ui.Error("补丁档有问题", $"{archive.Name}：{text}（0x{code:X8}）\n先试「重排归档」，还不行就换新档重新注入。");
    });

    private Task RebuildListfileAsync() => RunAsync("正在重建清单…", async () =>
    {
        var archive = SelectedArchive;
        if (archive == null || App.Mpq == null) return;
        var count = await Task.Run(() => App.Mpq.RebuildListfile(archive.Path, Compress));
        Messages.Add($"{archive.Name} 清单已重建：{count} 条");
        Ui.Toast("清单已重建", "ok");
        await LoadArchiveAsync();
    });

    private IProgress<(int done, int total, string message)> MakeProgress(string stage)
    {
        Stage = stage + "…";
        Progress = 0;
        return new Progress<(int done, int total, string message)>(p =>
        {
            Progress = p.total > 0 ? Math.Min(100, p.done * 100.0 / p.total) : 0;
            Stage = p.message;
        });
    }

    private void Report(InjectReport report)
    {
        foreach (var message in report.Messages.Take(200)) Messages.Add(message);
        var summary = $"完成：新增 {report.Added}，跳过 {report.Skipped}，失败 {report.Failed}，清单登记 {report.Listed}";
        Messages.Add(summary);
        if (report.Ok) Ui.Toast(summary, "ok");
        else Ui.Error("有一部分没成功", summary + "\n" + string.Join("\n", report.Messages.TakeLast(5)));
        Progress = 0;
        Stage = "";
    }
}

//By leewheel 20261214 补丁档卡片的界面模型（名字、大小、条目数、状态）
public sealed class ArchiveItemViewModel : ObservableObject
{
    public ArchiveItemViewModel(ArchiveInfo info) => Apply(info);

    public string Path { get; private set; } = "";
    public string Name { get; private set; } = "";
    public long Bytes { get; private set; }
    public uint Files { get; private set; }
    public DateTime Modified { get; private set; }
    public string Error { get; private set; } = "";

    public string SizeText => Bytes > 0 ? $"{Bytes / 1048576.0:0.0} MB" : "—";
    public string FilesText => Files > 0 ? $"{Files} 个文件" : "空档 / 未读取";
    public string ModifiedText => Modified == default ? "" : Modified.ToString("MM-dd HH:mm");
    public string StateText => string.IsNullOrEmpty(Error) ? "正常" : "读取失败";
    public bool IsPatch => Name.StartsWith("patch", StringComparison.OrdinalIgnoreCase);

    public void Apply(ArchiveInfo info)
    {
        Path = info.Path;
        Name = info.Name;
        Bytes = info.Bytes;
        Files = info.Files;
        Modified = info.Modified;
        Error = info.Error ?? "";
        OnPropertyChanged(nameof(Name));
        OnPropertyChanged(nameof(SizeText));
        OnPropertyChanged(nameof(FilesText));
        OnPropertyChanged(nameof(ModifiedText));
        OnPropertyChanged(nameof(StateText));
        OnPropertyChanged(nameof(Path));
        OnPropertyChanged(nameof(IsPatch));
    }
}