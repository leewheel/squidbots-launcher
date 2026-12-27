using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace COALauncher.Views;

//By leewheel 20261225 全局共享 WebView2 环境（单进程内所有 WebView2 控件复用同一个 CoreWebView2Environment）
//By leewheel 20261227 两项关键修复（实机「资料站白屏/浏览器能开启动器不能开」根因）：
//  1) UserDataFolder 按启动器所在包独立（<exe目录>\configs\webview2-data，便携且互不抢占）：
//     原来全机共用 %LocalAppData%\COALauncher\WebView2Data，当旧版启动器已在该目录起了浏览器主进程时，
//     新版进程会挂到同一浏览器进程上，导致 --no-sandbox 等命令行参数不生效、渲染沙箱继续崩溃。
//  2) 本机 Chromium 渲染沙箱被系统第三方注入/防护环境杀崩（RenderProcessExited/Crashed → ConnectionAborted），
//     内嵌只加载本地 coa-data 与 127.0.0.1 面板，故统一加 --no-sandbox 保证渲染可用。
public static class WebView2EnvProvider
{
    private static readonly Lazy<Task<CoreWebView2Environment>> SharedEnv = new(CreateSharedEnvAsync);

    private static async Task<CoreWebView2Environment> CreateSharedEnvAsync()
    {
        var exeDir = Path.GetDirectoryName(Environment.ProcessPath) ?? AppDomain.CurrentDomain.BaseDirectory;
        string dir;
        try
        {
            dir = Path.Combine(exeDir, "configs", "webview2-data");
            Directory.CreateDirectory(dir);
        }
        catch
        {
            var baseDir = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (string.IsNullOrWhiteSpace(baseDir)) baseDir = Path.GetTempPath();
            var hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
                System.Text.Encoding.UTF8.GetBytes(exeDir.ToUpperInvariant()))).Substring(0, 12);
            dir = Path.Combine(baseDir, "COALauncher", "WebView2Data-" + hash);
            Directory.CreateDirectory(dir);
        }
        var opt = new CoreWebView2EnvironmentOptions { AdditionalBrowserArguments = "--no-sandbox" };
        var createTask = CoreWebView2Environment.CreateAsync(null, dir, opt);
        var finished = await Task.WhenAny(createTask, Task.Delay(TimeSpan.FromSeconds(30))).ConfigureAwait(false);
        if (finished != createTask) throw new TimeoutException($"WebView2 浏览器环境创建超时（30 秒，目录：{dir}）");
        return await createTask.ConfigureAwait(false);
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
            {
                var initTask = browser.EnsureCoreWebView2Async(env);
                var finished = await Task.WhenAny(initTask, Task.Delay(TimeSpan.FromSeconds(30))).ConfigureAwait(false);
                if (finished != initTask) throw new TimeoutException("WebView2 控件初始化超时（30 秒）");
                await initTask.ConfigureAwait(false);
            }
        }
        finally
        {
            initGate.Release();
        }
    }
}
//End By leewheel
