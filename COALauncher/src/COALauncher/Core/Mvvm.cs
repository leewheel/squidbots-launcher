using System;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using System.Windows.Input;

namespace COALauncher.Core;

//By leewheel 20261226 命令可用状态刷新合并器：把同一批状态/忙碌/按键触发的几十上百次 InvalidateRequerySuggested 合并为一次。
// 原写法在 15 页常驻可视树 + 几十个 CanExecute 内做 File.Exists 磁盘探测时，单次刷新就是几百次系统调用。
public static class UiCommandRefresh
{
    private static System.Windows.Threading.DispatcherTimer _timer;

    public static void Request()
    {
        var app = System.Windows.Application.Current;
        if (app == null) { CommandManager.InvalidateRequerySuggested(); return; }
        if (!app.Dispatcher.CheckAccess())
        {
            app.Dispatcher.BeginInvoke(new Action(Request), System.Windows.Threading.DispatcherPriority.Background);
            return;
        }
        if (_timer == null)
        {
            _timer = new System.Windows.Threading.DispatcherTimer(System.Windows.Threading.DispatcherPriority.Background)
            {
                Interval = TimeSpan.FromMilliseconds(80)
            };
            _timer.Tick += (_, _) =>
            {
                _timer.Stop();
                CommandManager.InvalidateRequerySuggested();
            };
        }
        if (!_timer.IsEnabled) _timer.Start();
    }
}
//End By leewheel

//By leewheel 20261214 轻量 MVVM 基类：不引第三方包，保证单文件发布无额外依赖
public abstract class ObservableObject : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler PropertyChanged;

    protected bool Set<T>(ref T field, T value, [CallerMemberName] string name = null)
    {
        if (Equals(field, value)) return false;
        field = value;
        OnPropertyChanged(name);
        return true;
    }

    protected void OnPropertyChanged([CallerMemberName] string name = null)
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }

    //By leewheel 20261214 供视图模型显式通知某个计算属性（如 CanRun、Header）
    public void Raise(string name) => OnPropertyChanged(name);
    //End By leewheel
}

public sealed class RelayCommand : ICommand
{
    private readonly Action<object> _run;
    private readonly Func<object, bool> _can;

    public RelayCommand(Action run, Func<bool> can = null)
    {
        _run = _ => run();
        _can = can == null ? null : _ => can();
    }

    public RelayCommand(Action<object> run, Func<object, bool> can = null)
    {
        _run = run;
        _can = can;
    }

    public bool CanExecute(object parameter) => _can == null || _can(parameter);
    public void Execute(object parameter) => _run(parameter);
    public event EventHandler CanExecuteChanged
    {
        add => CommandManager.RequerySuggested += value;
        remove => CommandManager.RequerySuggested -= value;
    }
}

/// <summary>异步命令：执行期间自动禁用，异常交给调用方给的回调，绝不让 UI 线程炸掉。</summary>
public sealed class AsyncCommand : ICommand, INotifyPropertyChanged
{
    private readonly Func<object, Task> _run;
    private readonly Func<object, bool> _can;
    private bool _busy;

    public AsyncCommand(Func<Task> run, Func<bool> can = null, Action<Exception> onError = null)
    {
        _run = _ => run();
        _can = can == null ? null : _ => can();
        OnError = onError;
    }

    public AsyncCommand(Func<object, Task> run, Func<object, bool> can = null, Action<Exception> onError = null)
    {
        _run = run;
        _can = can;
        OnError = onError;
    }

    public Action<Exception> OnError { get; set; }

    public bool IsBusy
    {
        get => _busy;
        private set
        {
            if (_busy == value) return;
            _busy = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsBusy)));
            UiCommandRefresh.Request();
        }
    }

    public bool CanExecute(object parameter) => !_busy && (_can == null || _can(parameter));

    //By leewheel 20261214 让视图模型能主动重算按钮可用状态（20261226 走合并节流）
    public void RaiseCanExecuteChanged() => UiCommandRefresh.Request();
    //End By leewheel

    public async void Execute(object parameter)
    {
        if (!CanExecute(parameter)) return;
        IsBusy = true;
        try
        {
            await _run(parameter);
        }
        catch (Exception ex)
        {
            OnError?.Invoke(ex);
        }
        finally
        {
            IsBusy = false;
        }
    }

    public event EventHandler CanExecuteChanged
    {
        add => CommandManager.RequerySuggested += value;
        remove => CommandManager.RequerySuggested -= value;
    }

    public event PropertyChangedEventHandler PropertyChanged;
}