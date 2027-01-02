using System;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;

namespace COALauncher.Views;

//By leewheel 20261231 COA 玩家手册页：
//  手册 = 整合包 Document\COA玩家手册\（HTML + 素材目录，随整合包/更新包分发，不占 exe 体积）。
//  WebView2 用 SetVirtualHostNameToFolderMapping 把 manual.local 映射到手册目录，相对路径素材原样可用；
//  初始化复用 Dashboard 的全局 WebView2EnvProvider 单例 + 可见才加载（避免隐藏页初始化卡顿）。
//By leewheel 20270102：移除「在浏览器打开 / 打开手册目录」，改为手册内全文实时搜索 + 命中高亮跳转。
public partial class HelpView : UserControl
{
    private readonly SemaphoreSlim _initGate = new(1, 1);
    private readonly DispatcherTimer _searchTimer;
    private bool _navigated;
    private bool _scriptInjected;
    private int _searchSeq;
    private string _pendingQuery = "";

    // 不改动手册 DOM 结构，用 Selection + Range 定位命中文本并滚动；高亮色与主题一致。
    private const string SearchScript = """
(() => {
  if (window.__coaFind) return;
  const style = document.createElement('style');
  style.textContent = '::selection{background:#6BE6FC!important;color:#06131D!important;}';
  document.head.appendChild(style);
  // 版本联动：手册里的静态「启动器 X / 核心 Y」徽章与图注随当前实机版本刷新
  const appVer = __APP_VER__, coreVer = __CORE_VER__;
  if (appVer || coreVer) {
    const vtw = document.createTreeWalker(document.body, NodeFilter.SHOW_TEXT, null);
    let vt;
    while ((vt = vtw.nextNode()) !== null) {
      let v = vt.nodeValue;
      if (appVer) v = v.replace(/(启动器\s*)1\.0\.\d+/g, '$1' + appVer);
      if (coreVer) v = v.replace(/(核心\s*)\d{4}\.\d{2}\.\d{2}/g, '$1' + coreVer);
      if (v !== vt.nodeValue) vt.nodeValue = v;
    }
  }
  const hits = [];
  const walker = document.createTreeWalker(document.body, NodeFilter.SHOW_TEXT, {
    acceptNode(n) {
      const p = n.parentElement;
      if (!p || /^(SCRIPT|STYLE|NOSCRIPT)$/.test(p.tagName)) return NodeFilter.FILTER_REJECT;
      if (!n.nodeValue || !n.nodeValue.trim()) return NodeFilter.FILTER_REJECT;
      return NodeFilter.FILTER_ACCEPT;
    }
  });
  window.__coaFind = function(q, step) {
    const sel = document.getSelection();
    sel.removeAllRanges();
    hits.length = 0;
    if (!q) { window.__coaQ = ''; window.__coaCur = 0; return JSON.stringify({total:0,index:0,snippet:''}); }
    const low = q.toLowerCase();
    walker.currentNode = document.body;
    let n;
    while ((n = walker.nextNode()) !== null) {
      const t = n.nodeValue, lt = t.toLowerCase();
      let pos = lt.indexOf(low);
      while (pos >= 0) {
        hits.push({node:n, start:pos, end:pos + q.length});
        pos = lt.indexOf(low, pos + Math.max(1, q.length));
      }
    }
    if (!hits.length) { window.__coaQ = q; window.__coaCur = 0; return JSON.stringify({total:0,index:0,snippet:''}); }
    let cur = (q === window.__coaQ) ? (window.__coaCur + step) : 0;
    cur = ((cur % hits.length) + hits.length) % hits.length;
    window.__coaQ = q; window.__coaCur = cur;
    const h = hits[cur];
    const r = document.createRange();
    r.setStart(h.node, h.start); r.setEnd(h.node, h.end);
    sel.addRange(r);
    (h.node.parentElement || document.body).scrollIntoView({behavior:'smooth', block:'center'});
    const s = h.node.nodeValue.slice(Math.max(0, h.start - 30), h.end + 30).replace(/\s+/g, ' ').trim();
    return JSON.stringify({total:hits.length, index:cur + 1, snippet:s});
  };
})();
""";

    public HelpView()
    {
        InitializeComponent();
        _searchTimer = new DispatcherTimer(TimeSpan.FromMilliseconds(220), DispatcherPriority.Background,
            (_, _) => RunSearch(0), Dispatcher);
        _searchTimer.Stop();
        IsVisibleChanged += (_, _) =>
        {
            if (!IsLoaded) return;
            if (IsVisible) SyncBrowser();
        };
        Loaded += (_, _) => { if (IsVisible) SyncBrowser(); };
    }

    /// <summary>手册根目录：&lt;整合包&gt;\Document\COA玩家手册。</summary>
    public static string ManualDir => Path.Combine(
        Services.AppServices.Current?.Paths?.PackRoot ?? "", "Document", "COA玩家手册");

    public static string ManualHtmlPath => Path.Combine(ManualDir, "COA玩家手册.html");

    private async void SyncBrowser()
    {
        try
        {
            if (!File.Exists(ManualHtmlPath))
            {
                MissingPanel.Visibility = Visibility.Visible;
                return;
            }
            MissingPanel.Visibility = Visibility.Collapsed;
            if (_navigated) return;   // 手册是静态文件，本会话只导航一次
            await WebView2EnvProvider.EnsureInitializedAsync(Browser, _initGate);
            var core = Browser.CoreWebView2;
            if (core == null) return;
            core.Settings.AreDefaultContextMenusEnabled = true;
            core.Settings.AreDevToolsEnabled = false;
            core.NavigationCompleted += OnNavigationCompleted;
            core.SetVirtualHostNameToFolderMapping("manual.local", ManualDir,
                CoreWebView2HostResourceAccessKind.Allow);
            core.Navigate("https://manual.local/" + Uri.EscapeDataString("COA玩家手册.html"));
            _navigated = true;
        }
        catch (Exception)
        {
            // WebView2 运行库缺失等：显示占位文案，不弹窗打断
            MissingPanel.Visibility = Visibility.Visible;
        }
    }

    private async void OnNavigationCompleted(object? sender, CoreWebView2NavigationCompletedEventArgs e)
    {
        try
        {
            if (!e.IsSuccess || Browser.CoreWebView2 == null) return;
            var script = SearchScript
                .Replace("__APP_VER__", JsonSerializer.Serialize(Services.AppServices.Current?.AppVersion ?? ""))
                .Replace("__CORE_VER__", JsonSerializer.Serialize(Services.AppServices.Current?.Repack?.CoreVersion ?? ""));
            await Browser.CoreWebView2.ExecuteScriptAsync(script);
            _scriptInjected = true;
            if (!string.IsNullOrWhiteSpace(_pendingQuery))
            {
                var q = _pendingQuery;
                _pendingQuery = "";
                SearchBox.Text = q;
                RunSearch(0);
            }
        }
        catch { }
    }

    private void OnSearchTextChanged(object sender, TextChangedEventArgs e)
    {
        _searchTimer.Stop();
        if (string.IsNullOrWhiteSpace(SearchBox.Text))
        {
            SearchCount.Text = "";
            if (_scriptInjected) RunSearch(0);
            return;
        }
        _searchTimer.Start();
    }

    private void OnSearchKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            _searchTimer.Stop();
            RunSearch(1);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            _searchTimer.Stop();
            SearchBox.Text = "";
            SearchCount.Text = "";
            RunSearch(0);
            e.Handled = true;
        }
    }

    private void OnPrevHit(object sender, RoutedEventArgs e) => RunSearch(-1);

    private void OnNextHit(object sender, RoutedEventArgs e) => RunSearch(1);

    private async void RunSearch(int step)
    {
        var q = SearchBox.Text?.Trim() ?? "";
        if (!_scriptInjected || Browser.CoreWebView2 == null)
        {
            _pendingQuery = q;
            if (IsVisible) SyncBrowser();
            return;
        }
        if (string.IsNullOrEmpty(q))
        {
            SearchCount.Text = "";
            try { await Browser.CoreWebView2.ExecuteScriptAsync("window.__coaFind('',0)"); } catch { }
            return;
        }
        var seq = ++_searchSeq;
        try
        {
            var raw = await Browser.CoreWebView2.ExecuteScriptAsync(
                $"window.__coaFind({JsonSerializer.Serialize(q)}, {step})");
            if (seq != _searchSeq) return;
            var inner = JsonDocument.Parse(raw).RootElement.GetString() ?? "{}";
            using var doc = JsonDocument.Parse(inner);
            var total = doc.RootElement.TryGetProperty("total", out var t) ? t.GetInt32() : 0;
            var index = doc.RootElement.TryGetProperty("index", out var i) ? i.GetInt32() : 0;
            SearchCount.Text = total == 0 ? "无匹配" : $"{index} / {total}";
        }
        catch { SearchCount.Text = ""; }
    }

    private void OnOpenFolder(object sender, RoutedEventArgs e)
    {
        try
        {
            var dir = ManualDir;
            if (!Directory.Exists(dir)) dir = Path.GetDirectoryName(ManualDir) ?? "";
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(dir) { UseShellExecute = true });
        }
        catch { }
    }
}
