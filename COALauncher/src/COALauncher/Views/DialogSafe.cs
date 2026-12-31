using System;
using System.Windows;

namespace COALauncher.Views;

/// <summary>
/// 安全关闭窗口：模态窗口（ShowDialog 打开）设置 DialogResult；
/// 非模态（Show 打开）或状态异常时直接 Close，避免
/// 「只能在创建 Window 并且作为对话框显示之后才能设置 DialogResult」崩溃。
/// </summary>
public static class DialogSafe
{
    public static void Close(Window w, bool result)
    {
        if (w is null) return;
        try { w.DialogResult = result; }
        catch (InvalidOperationException)
        {
            try { w.Close(); } catch { /* 已关闭等情况忽略 */ }
        }
    }
}
