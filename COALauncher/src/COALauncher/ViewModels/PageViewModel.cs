using System;
using System.Threading.Tasks;
using COALauncher.Core;
using COALauncher.Services;

namespace COALauncher.ViewModels;

//By leewheel 20261214 页面基类：统一的忙碌状态、错误兜底，页面里所有异步操作都走 RunAsync
public abstract class PageViewModel : ObservableObject
{
    protected PageViewModel(AppServices app, Ui ui)
    {
        App = app;
        Ui = ui;
    }

    public AppServices App { get; }
    public Ui Ui { get; }

    private bool _busy;
    public bool IsBusy
    {
        get => _busy;
        protected set
        {
            if (Set(ref _busy, value))
                COALauncher.Core.UiCommandRefresh.Request();   //By leewheel 20261226 busy 变化合并刷新按钮状态，避免连续触发全局重查
        }
    }

    private string _busyText = "";
    public string BusyText
    {
        get => _busyText;
        protected set => Set(ref _busyText, value);
    }

    public async Task RunAsync(string busy, Func<Task> action)
    {
        if (IsBusy) return;
        IsBusy = true;
        BusyText = busy;
        try
        {
            await action();
        }
        catch (OperationCanceledException)
        {
            // 用户取消，不当作错误
        }
        catch (Exception ex)
        {
            App.Log.Error($"{busy} 失败：{ex.Message}");
            Ui.Error("出错了", ex.Message);
        }
        finally
        {
            IsBusy = false;
            BusyText = "";
        }
    }

    protected void Notify(string message, string level = "info") => Ui.Toast(message, level);
}