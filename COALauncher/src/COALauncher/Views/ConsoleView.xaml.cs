using System;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using COALauncher.ViewModels;

namespace COALauncher.Views;

public partial class ConsoleView : UserControl
{
    private ScrollViewer _logScrollViewer;
    private bool _programmaticScroll;
    private bool _stickToBottom = true;
    private double _lastGoodOffset;
    private DateTime _lastUserInputAt = DateTime.MinValue;
    private ConsoleViewModel _vm;

    public ConsoleView()
    {
        InitializeComponent();
        DataContextChanged += (_, _) => HookViewModel();
        Loaded += (_, _) =>
        {
            HookViewModel();
            EnsureScrollViewer();
            if (_stickToBottom) ScheduleScrollEnd();
        };
        IsVisibleChanged += (_, e) =>
        {
            if (IsVisible && _stickToBottom && (_vm?.AutoScrollLogs ?? true)) ScheduleScrollEnd();
        };

        // 只在真实用户输入时更新「贴底/阅读位置」，忽略 WPF 因 Text 重写产生的内部滚动复位
        ServerLogBox.PreviewMouseWheel += (_, _) => MarkUserInputAndSync();
        ServerLogBox.PreviewMouseLeftButtonDown += (_, _) => MarkUserInputAndSync();
        ServerLogBox.PreviewMouseLeftButtonUp += (_, _) => MarkUserInputAndSync();
        ServerLogBox.KeyUp += (_, e) =>
        {
            if (e.Key is Key.Up or Key.Down or Key.PageUp or Key.PageDown or Key.Home or Key.End)
                MarkUserInputAndSync();
        };
    }

    private void HookViewModel()
    {
        if (_vm != null) _vm.PropertyChanged -= Vm_PropertyChanged;
        _vm = DataContext as ConsoleViewModel;
        if (_vm != null) _vm.PropertyChanged += Vm_PropertyChanged;
    }

    private void Vm_PropertyChanged(object sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ConsoleViewModel.AutoScrollLogs))
        {
            if (_vm?.AutoScrollLogs == true)
            {
                _stickToBottom = true;
                ScheduleScrollEnd();
            }
            return;
        }
        if (e.PropertyName != nameof(ConsoleViewModel.Log)) return;

        EnsureScrollViewer();
        if (_logScrollViewer == null) return;

        var wantBottom = (_vm?.AutoScrollLogs ?? true) && _stickToBottom;
        var restoreOffset = _lastGoodOffset;
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
        {
            EnsureScrollViewer();
            if (_logScrollViewer == null) return;
            if (wantBottom)
            {
                ScrollToEndNow();
            }
            else
            {
                _programmaticScroll = true;
                try
                {
                    _logScrollViewer.ScrollToVerticalOffset(Math.Min(restoreOffset, _logScrollViewer.ScrollableHeight));
                    _lastGoodOffset = _logScrollViewer.VerticalOffset;
                }
                finally { _programmaticScroll = false; }
            }
        }));
    }

    private void MarkUserInputAndSync()
    {
        _lastUserInputAt = DateTime.UtcNow;
        // 等本次滚轮/拖拽/按键生效后再读位置
        Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
        {
            EnsureScrollViewer();
            if (_logScrollViewer == null) return;
            _lastGoodOffset = _logScrollViewer.VerticalOffset;
            _stickToBottom = _logScrollViewer.ScrollableHeight <= 0
                || _logScrollViewer.VerticalOffset >= _logScrollViewer.ScrollableHeight - 32;
        }));
        // 拖拽滚动条松手后 Thumb 还可能轻微补间，Background 优先级再校一次
        Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
        {
            EnsureScrollViewer();
            if (_logScrollViewer == null) return;
            if ((DateTime.UtcNow - _lastUserInputAt).TotalMilliseconds < 800)
            {
                _lastGoodOffset = _logScrollViewer.VerticalOffset;
                _stickToBottom = _logScrollViewer.ScrollableHeight <= 0
                    || _logScrollViewer.VerticalOffset >= _logScrollViewer.ScrollableHeight - 32;
            }
        }));
    }

    private void JumpToLatest_Click(object sender, RoutedEventArgs e)
    {
        _stickToBottom = true;
        if (_vm != null && !_vm.AutoScrollLogs) _vm.AutoScrollLogs = true;
        ScrollToEndNow();
    }

    private void EnsureScrollViewer()
    {
        if (_logScrollViewer != null) return;
        _logScrollViewer = FindDescendantScrollViewer(ServerLogBox);
    }

    private void ScheduleScrollEnd()
    {
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(ScrollToEndNow));
    }

    private void ScrollToEndNow()
    {
        EnsureScrollViewer();
        _programmaticScroll = true;
        try
        {
            if (_logScrollViewer != null)
            {
                _logScrollViewer.ScrollToEnd();
                _logScrollViewer.UpdateLayout();
                _logScrollViewer.ScrollToEnd();
                _lastGoodOffset = _logScrollViewer.VerticalOffset;
            }
            _stickToBottom = true;
        }
        finally { _programmaticScroll = false; }
    }

    private static ScrollViewer FindDescendantScrollViewer(DependencyObject root)
    {
        if (root == null) return null;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is ScrollViewer sv) return sv;
            var inner = FindDescendantScrollViewer(child);
            if (inner != null) return inner;
        }
        return null;
    }
}
