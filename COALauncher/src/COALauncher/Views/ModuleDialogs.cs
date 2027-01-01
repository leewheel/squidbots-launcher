using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using COALauncher.Services;

namespace COALauncher.Views;

//By leewheel 20261224 模块页两个原版弹窗：拍卖行参数（ahbotDialog）与语言模型参数（mindDialog）
public static class ModuleDialogs
{
    private static TextBlock H(string text) => new() { Text = text, FontSize = 13, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 12, 0, 6), TextWrapping = TextWrapping.Wrap };
    private static TextBlock Note(string text)
    {
        var tb = new TextBlock { Text = text, Opacity = 0.8, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) };
        Services.FontScaleService.BindNote(tb, 11.5);
        return tb;
    }
    private static CheckBox Cb(string text, bool checkedState) => new() { Content = text, IsChecked = checkedState, Margin = new Thickness(0, 4, 0, 4) };
    private static TextBox Tb(string text) => new() { Text = text ?? "", Style = (Style)Application.Current.Resources["Input"], Margin = new Thickness(0, 0, 0, 4) };
    private static Button ChoiceBtn(string label, string value, Func<string> getter, Action<string> setter)
    {
        var b = new Button { Content = label, Style = (Style)Application.Current.Resources["Btn"], Padding = new Thickness(10, 5, 10, 5), Margin = new Thickness(0, 0, 6, 6), MinWidth = 72 };
        void Refresh() { b.FontWeight = getter() == value ? FontWeights.Bold : FontWeights.Normal; b.BorderThickness = getter() == value ? new Thickness(2) : new Thickness(1); }
        b.Click += (_, _) => { setter(value); Refresh(); };
        Refresh();
        return b;
    }

    public static async System.Threading.Tasks.Task ShowAhbotDialogAsync(Ui ui, ModulesMainService svc, string realmKey, Action<string> onSaved)
    {
        var v = svc.ReadAhbot(realmKey);
        var panel = new StackPanel();
        panel.Children.Add(Note(realmKey == ""
            ? "拍卖行机器人（Gavelgrin）的收购与上架行为参数。修改后若主服正在运行会立即发送 ahbot reload，否则下次开服生效。"
            : "只保存到当前国度自己的配置差异（settings.json）。若该国度正在运行会立即重读拍卖行配置，否则下次启动该国度生效。"));

        var cbBuyer = Cb("开启收购玩家的商品（关闭后只卖不收）", v.Buyer);
        panel.Children.Add(cbBuyer);

        panel.Children.Add(H("上架节奏（buyer 开启时生效）"));
        var pace = v.Pace;
        var pacePanel = new StackPanel { Orientation = Orientation.Horizontal };
        Action refreshPace = () => { };
        var paceButtons = new List<Button>();
        foreach (var p in new[] { new KeyValuePair<string, string>("slow", "慢（5~15分/轮，每轮1件）"), new("normal", "标准（1~3分/轮，每轮3件）"), new("fast", "快（1分/轮，每轮5件）") })
        {
            var local = p.Key;
            paceButtons.Add(ChoiceBtn(p.Value, local, () => pace, s => pace = s));
        }
        foreach (var b in paceButtons) pacePanel.Children.Add(b);
        panel.Children.Add(pacePanel);
        panel.Children.Add(Note("若 conf 里是自定义数值（custom），此处不改节奏则保持原样不动。"));

        panel.Children.Add(H("收购价格上限（可接受物品价格的百分比，50 ~ 100）"));
        var tbPrice = Tb(v.Price.ToString());
        panel.Children.Add(tbPrice);
        panel.Children.Add(Note("原版默认 65（即物品基准价的 65%），数值越低越不容易高价买入。"));

        var cbCoa = Cb("使用 COA 完整物品价值覆盖（CoA Prices）", v.CoaPrices);
        panel.Children.Add(cbCoa);

        panel.Children.Add(H("单个玩家每天最大被收购次数（0 ~ 50）"));
        var tbPer = Tb(v.PerSeller.ToString());
        panel.Children.Add(tbPer);

        CheckBox cbInstant = null;
        if (v.InstantKnown)
        {
            cbInstant = Cb("立即竞拍买家挂单（Buyer.InstantBids）", v.Instant ?? true);
            panel.Children.Add(cbInstant);
        }

        panel.Children.Add(H("上架规模（每个拍卖行挂出的物品数量）"));
        var size = v.Size;
        var sizePanel = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var s in new[] { new KeyValuePair<string, string>("small", "小（700/700/100）"), new("normal", "标准（1400/1400/200）"), new("large", "大（2800/2800/400）") })
        {
            var local = s.Key;
            sizePanel.Children.Add(ChoiceBtn(s.Value, local, () => size, x => size = x));
        }
        panel.Children.Add(sizePanel);
        panel.Children.Add(Note("顺序为：联盟 / 部落 / 中立（藏宝海湾）拍卖行。若当前为自定义数值，不选择则不覆盖。"));

        var saved = ui.ShowForm(realmKey == "" ? "拍卖行设置（主服）" : $"拍卖行设置（国度 {realmKey}）", panel, "保存并应用", () =>
        {
            try
            {
                if (!int.TryParse(tbPrice.Text.Trim(), out var price) || price < 50 || price > 100) throw new InvalidOperationException("收购价格上限必须是 50 到 100 之间的整数。");
                if (!int.TryParse(tbPer.Text.Trim(), out var per) || per < 0 || per > 50) throw new InvalidOperationException("单个卖家每天收购上限必须是 0 到 50 之间的整数。");
                var nv = new AhbotValues
                {
                    Buyer = cbBuyer.IsChecked == true,
                    Pace = pace,
                    Price = price,
                    CoaPrices = cbCoa.IsChecked == true,
                    PerSeller = per,
                    Instant = cbInstant == null ? v.Instant : cbInstant.IsChecked == true,
                    Size = size,
                };
                //By leewheel 20261226 Task.Run 隔离同步等待：弹窗回调在主线程执行，禁止直接 .GetResult() 等捕获 UI 上下文的异步
                System.Threading.Tasks.Task.Run(() => svc.SaveAhbotAsync(nv, realmKey)).GetAwaiter().GetResult();
                return true;
            }
            catch (Exception ex)
            {
                MessageBox.Show(ex.Message, "无法保存拍卖行设置", MessageBoxButton.OK, MessageBoxImage.Warning);
                return false;
            }
        });
        if (saved && onSaved != null) onSaved("拍卖行设置已保存");
        await System.Threading.Tasks.Task.CompletedTask;
    }

    public static void ShowMindDialog(Ui ui, ModulesMainService svc, Action<string> onSaved)
    {
        var m = svc.ReadMindSettings();
        var panel = new StackPanel();
        panel.Children.Add(Note("语言模型让机器人用自己的话聊天并感知世界。模型跑在你本机（如 Ollama），不配置也不影响基础机器人功能。允许服务器运行中保存，重启后生效。"));
        var cbEnable = Cb("启用语言模型（AiPlayerbot.CoaMind.Enable）", m.Enable);
        panel.Children.Add(cbEnable);
        panel.Children.Add(H("服务地址（必须以 http:// 开头）"));
        var tbUrl = Tb(m.Url);
        panel.Children.Add(tbUrl);
        panel.Children.Add(H("模型名称"));
        var tbModel = Tb(m.Model);
        panel.Children.Add(tbModel);
        panel.Children.Add(H("模型驻留内存分钟数（1 ~ 60）"));
        var tbKeep = Tb(m.KeepAlive.ToString());
        panel.Children.Add(tbKeep);
        panel.Children.Add(H("请求超时时间（毫秒，1000 ~ 30000）"));
        var tbTimeout = Tb(m.Timeout.ToString());
        panel.Children.Add(tbTimeout);

        var ok = ui.ShowForm("语言模型设置（CoA Mind）", panel, "保存", () =>
        {
            try
            {
                if (!int.TryParse(tbKeep.Text.Trim(), out var keep)) throw new InvalidOperationException("驻留分钟数必须是整数。");
                if (!int.TryParse(tbTimeout.Text.Trim(), out var timeout)) throw new InvalidOperationException("超时时间必须是整数毫秒。");
                //By leewheel 20261226 Task.Run 隔离同步等待：防主线程死锁
                System.Threading.Tasks.Task.Run(() => svc.SaveMindAsync(new MindValues { Enable = cbEnable.IsChecked == true, Url = tbUrl.Text.Trim(), Model = tbModel.Text.Trim(), KeepAlive = keep, Timeout = timeout })).GetAwaiter().GetResult();
                return true;
            }
            catch (Exception ex)
            {
                MessageBox.Show(ex.Message, "无法保存语言模型设置", MessageBoxButton.OK, MessageBoxImage.Warning);
                return false;
            }
        });
        if (ok && onSaved != null) onSaved("语言模型设置已保存到 playerbots.conf，重启服务器后生效");
    }
}
//End By leewheel
