using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace COALauncher.Views;

//By leewheel 20261225 全局共享 WebView2 环境（修资料站/机器人面板内嵌浏览器报
//「WebView2 was already initialized with a different CoreWebView2Environment」）：
//  1) 全进程只创建一个 CoreWebView2Environment 实例并复用（多控件共用同一环境不会冲突）；
//  2) 每个 WebView2 控件用各自的 SemaphoreSlim 串行化初始化，且以 Browser.CoreWebView2 != null 为已初始化判据，
//     一旦初始化成功绝不再次调用 EnsureCoreWebView2Async，彻底杜绝重复初始化与并发竞态。
public static class WebView2EnvProvider
{
    private static readonly Lazy<Task<CoreWebView2Environment>> SharedEnv = new(CreateSharedEnvAsync);

    private static async Task<CoreWebView2Environment> CreateSharedEnvAsync()
    {
        var baseDir = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (string.IsNullOrWhiteSpace(baseDir)) baseDir = Path.GetTempPath();
        var dir = Path.Combine(baseDir, "COALauncher", "WebView2Data");
        Directory.CreateDirectory(dir);
        return await CoreWebView2Environment.CreateAsync(null, dir).ConfigureAwait(false);
    }

    public static Task<CoreWebView2Environment> GetEnvironmentAsync() => SharedEnv.Value;

    /// <summary>串行确保指定 WebView2 已初始化；重复并发调用只会初始化一次。</summary>
    public static async Task EnsureInitializedAsync(WebView2 browser, SemaphoreSlim initGate)
    {
        await initGate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (browser.CoreWebView2 != null) return;
            var env = await GetEnvironmentAsync().ConfigureAwait(false);
            if (browser.CoreWebView2 == null)
                await browser.EnsureCoreWebView2Async(env).ConfigureAwait(false);
        }
        finally
        {
            initGate.Release();
        }
    }
}
//End By leewheel
