using System;
using System.IO;
using System.Windows.Input;
using COALauncher.Core;
using COALauncher.Services;

namespace COALauncher.ViewModels;

//By leewheel 20261214 数据信息页（对齐原版「数据信息」标签）：整包自带 coa-data 资料站，
// 原版用自定义协议 conquest://launcher/coa-data/ 显示，WPF 里直接用 WebView2 打开本地 index.html。
public sealed class CoaDataViewModel : PageViewModel
{
    public CoaDataViewModel(AppServices app, Ui ui) : base(app, ui)
    {
        RefreshCommand = new RelayCommand(() => ForceReload());//By leewheel 20261226 刷新按钮才强制重载，进页面不重载
        //End By leewheel
        OpenBrowserCommand = new RelayCommand(() => { if (File.Exists(IndexFile)) Ui.OpenUrl(new Uri(IndexFile).AbsoluteUri); });
        OpenFolderCommand = new RelayCommand(() => { if (Directory.Exists(Root)) Ui.OpenFolder(Root); });
    }

    public ICommand RefreshCommand { get; }
    public ICommand OpenBrowserCommand { get; }
    public ICommand OpenFolderCommand { get; }

    public string Root => Path.Combine(App.Paths.PackRoot, "coa-data");
    public string IndexFile => Path.Combine(Root, "index.html");
    public bool Available => File.Exists(IndexFile);

    public string Hint => Available
        ? "资料站来自整合包自带的 coa-data 目录，离线可看；内容更新会随整合包一起换。"
        : $"整合包里没有找到资料站：{IndexFile}";

    private string _embedUrl = "";
    public string EmbedUrl { get => _embedUrl; private set => Set(ref _embedUrl, value); }

    //By leewheel 20261226 修复切 TAB 卡死：区分「进入页面」和「点刷新」——
    // 以前每次切到数据 TAB 都换一个 ?t= 时间戳地址，WebView2 就整站（364 MB 资源）重载一次，切页瞬间卡死整机；
    // 现在进入页面只确保地址已设（首次才设），只有玩家手点「刷新」才带时间戳强制重读。
    public void Reload()
    {
        OnPropertyChanged(nameof(Available));
        OnPropertyChanged(nameof(Hint));
        if (!Available)
        {
            EmbedUrl = "";
            return;
        }
        if (string.IsNullOrEmpty(EmbedUrl))
            EmbedUrl = new Uri(IndexFile).AbsoluteUri;
    }

    // 手动刷新：带时间戳强制 WebView2 重新读盘，避免看到改之前的缓存页
    public void ForceReload()
    {
        OnPropertyChanged(nameof(Available));
        OnPropertyChanged(nameof(Hint));
        if (!Available)
        {
            EmbedUrl = "";
            return;
        }
        EmbedUrl = new Uri(IndexFile).AbsoluteUri + "?t=" + DateTime.Now.Ticks;
    }
    //End By leewheel
}