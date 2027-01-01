using System;
using System.Linq;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;

namespace COALauncher.Views;

//By leewheel 20261214 机器人帮助窗口：内容照抄原版 bot-help.js（离线可看），用一个极简 markdown 渲染成文档
public partial class BotHelpWindow : Window
{
    private static readonly Brush Accent = new SolidColorBrush(Color.FromRgb(0x35, 0xE0, 0xFF));
    private static readonly Brush TextBrush = new SolidColorBrush(Color.FromRgb(0xE6, 0xF6, 0xFF));
    private static readonly Brush Muted = new SolidColorBrush(Color.FromRgb(0x8F, 0xB4, 0xC7));
    private static readonly Brush Gold = new SolidColorBrush(Color.FromRgb(0xF2, 0xC8, 0x79));

    public BotHelpWindow()
    {
        InitializeComponent();
        Render(HelpMarkdown);
    }

    private void OnClose(object sender, RoutedEventArgs e) => Close();

    private void Render(string markdown)
    {
        var doc = new FlowDocument { PagePadding = new Thickness(0), FontFamily = new FontFamily("Microsoft YaHei UI"), Foreground = TextBrush };
        Services.FontScaleService.BindNote(doc, 13);
        var lines = markdown.Replace("\r\n", "\n").Split('\n');
        var i = 0;
        while (i < lines.Length)
        {
            var line = lines[i];
            var trimmed = line.Trim();

            if (trimmed.Length == 0) { i++; continue; }

            if (trimmed.StartsWith("```"))
            {
                i++;
                var code = new System.Text.StringBuilder();
                while (i < lines.Length && !lines[i].Trim().StartsWith("```")) code.AppendLine(lines[i++]);
                i++;
                var block = new Paragraph(new Run(code.ToString().TrimEnd()))
                {
                    FontFamily = new FontFamily("Consolas"),
                    FontSize = 12.5,
                    Foreground = Accent,
                    Background = new SolidColorBrush(Color.FromRgb(0x0B, 0x1C, 0x27)),
                    Padding = new Thickness(12, 8, 12, 8),
                    Margin = new Thickness(0, 4, 0, 10),
                };
                doc.Blocks.Add(block);
                continue;
            }

            if (trimmed.StartsWith("### ")) { doc.Blocks.Add(Head(trimmed[4..], 13.5, Gold, new Thickness(0, 10, 0, 4))); i++; continue; }
            if (trimmed.StartsWith("## ")) { doc.Blocks.Add(Head(trimmed[3..], 15.5, Accent, new Thickness(0, 16, 0, 6))); i++; continue; }
            if (trimmed.StartsWith("# ")) { doc.Blocks.Add(Head(trimmed[2..], 18, TextBrush, new Thickness(0, 0, 0, 8))); i++; continue; }
            if (trimmed == "---")
            {
                doc.Blocks.Add(new Paragraph { BorderBrush = new SolidColorBrush(Color.FromRgb(0x12, 0x29, 0x3A)), BorderThickness = new Thickness(0, 1, 0, 0), Margin = new Thickness(0, 10, 0, 10) });
                i++;
                continue;
            }

            // 表格：连续以 | 开头的行
            if (trimmed.StartsWith("|"))
            {
                var rows = new System.Collections.Generic.List<string>();
                while (i < lines.Length && lines[i].Trim().StartsWith("|")) rows.Add(lines[i++].Trim());
                var table = new Table { CellSpacing = 0, Margin = new Thickness(0, 4, 0, 10) };
                table.Columns.Add(new TableColumn { Width = new GridLength(240) });
                table.Columns.Add(new TableColumn());
                var group = new TableRowGroup();
                var first = true;
                foreach (var raw in rows)
                {
                    if (raw.Replace("|", "").Replace("-", "").Replace(":", "").Trim().Length == 0) continue;
                    var cells = raw.Trim('|').Split('|').Select(c => c.Trim()).ToArray();
                    var row = new TableRow();
                    for (var c = 0; c < 2; c++)
                    {
                        var content = c < cells.Length ? cells[c].Replace("\\|", "|") : "";
                        var run = new Run(content)
                        {
                            FontFamily = content.StartsWith(".") || content.Contains("AiPlayerbot") ? new FontFamily("Consolas") : new FontFamily("Microsoft YaHei UI"),
                            Foreground = first ? Accent : (c == 0 ? TextBrush : Muted),
                            FontWeight = first ? FontWeights.SemiBold : FontWeights.Normal,
                        };
                        row.Cells.Add(new TableCell(new Paragraph(run) { Margin = new Thickness(0, 3, 8, 3) })
                        {
                            BorderBrush = new SolidColorBrush(Color.FromRgb(0x12, 0x29, 0x3A)),
                            BorderThickness = new Thickness(0, 0, 0, 1),
                            Padding = new Thickness(0, 2, 0, 2),
                        });
                    }
                    group.Rows.Add(row);
                    first = false;
                }
                table.RowGroups.Add(group);
                doc.Blocks.Add(table);
                continue;
            }

            if (trimmed.StartsWith("- "))
            {
                var list = new List { MarkerStyle = TextMarkerStyle.Disc, Margin = new Thickness(18, 2, 0, 6), Padding = new Thickness(0) };
                while (i < lines.Length && lines[i].Trim().StartsWith("- "))
                {
                    list.ListItems.Add(new ListItem(new Paragraph(Inline(lines[i].Trim()[2..])) { Margin = new Thickness(0) }) { Margin = new Thickness(0, 1, 0, 1) });
                    i++;
                }
                doc.Blocks.Add(list);
                continue;
            }

            doc.Blocks.Add(new Paragraph(Inline(trimmed)) { Margin = new Thickness(0, 2, 0, 6), LineHeight = 21 });
            i++;
        }
        Doc.Document = doc;
    }

    private static Paragraph Head(string text, double size, Brush color, Thickness margin)
        => new(new Run(text) { FontSize = size, FontWeight = FontWeights.SemiBold, Foreground = color }) { Margin = margin };

    // 行内 **粗体** 与 `代码` 的极简处理
    private static Inline Inline(string text)
    {
        var span = new Span();
        var buffer = new System.Text.StringBuilder();
        for (var i = 0; i < text.Length; i++)
        {
            if (i + 1 < text.Length && text[i] == '*' && text[i + 1] == '*')
            {
                if (buffer.Length > 0) { span.Inlines.Add(new Run(buffer.ToString())); buffer.Clear(); }
                var end = text.IndexOf("**", i + 2, StringComparison.Ordinal);
                if (end < 0) { buffer.Append(text[i]); continue; }
                span.Inlines.Add(new Run(text[(i + 2)..end]) { FontWeight = FontWeights.SemiBold, Foreground = TextBrush });
                i = end + 1;
                continue;
            }
            if (text[i] == '`')
            {
                if (buffer.Length > 0) { span.Inlines.Add(new Run(buffer.ToString())); buffer.Clear(); }
                var end = text.IndexOf('`', i + 1);
                if (end < 0) { buffer.Append(text[i]); continue; }
                span.Inlines.Add(new Run(text[(i + 1)..end]) { FontFamily = new FontFamily("Consolas"), Foreground = Accent });
                i = end;
                continue;
            }
            buffer.Append(text[i]);
        }
        if (buffer.Length > 0) span.Inlines.Add(new Run(buffer.ToString()));
        return span;
    }

    //By leewheel 20261214 正文照抄原版 bot-help.js，一句都没删
    private const string HelpMarkdown = """
# 机器人帮助

这份说明全部内嵌在启动器里，不联网也能看。命令按“玩家能不能用”分节：前面都不需要 GM 权限。

## 一、最快上手：找队友

不需要 GM、不需要插件，直接在**公共频道**（综合/世界/寻求组队/区域/新人）打字，**前面不加点**：

```
lfg bot heal
```

会玩这个位置的机器人会私聊你，报上自己的职业、专精和等级。邀请它，它立刻入队、传送到你身边，之后像普通队友一样打。

角色词可以不写，也可以一次要多个：

```
lfg bot            → 所有位置
lfg bot tank       → 坦克
lfg bot heal       → 治疗
lfg bot tank dps   → 坦克和输出各一个
```

- 机器人答应你之后，大约 **2 分钟**内一定会接受邀请，过期就回去干自己的事；同一时间只能挂一个请求，过一小会儿可以再发。
- 系统会挑**离你等级最近**的机器人（默认相差 2 级以内），所以 12 级和 60 级都能用。
- 机器人默认不出现在 /who 列表里，lfg bot 就是专门用来找它们的。

## 二、和机器人说话

两种方式：

- **对全队说**：在队伍/团队频道打字，所有机器人都听。
- **对单个说**：/w 机器人名 命令，例如 /w 凯加林克 stats。

命令末尾加 ? 表示“只看不改”，比如 co ? 列出它的战斗策略，co +xxx 加一条，co -xxx 去掉一条。

| 命令 | 作用 |
| --- | --- |
| follow / stay / flee | 跟随 / 原地待命 / 逃跑 |
| attack | 攻击你的目标 |
| summon | 把它传送到你身边 |
| formation <名称> / position | 调整队形站位 |
| co ? / nc ? | 看它的战斗内/战斗外策略 |
| co +passive / co -passive | 让它别动手 / 恢复战斗 |
| stats | 看它的血量、法力、金币、背包空间 |
| talents spec list | 列出本职业所有专精（> 是它当前的） |
| talents spec <名称> | 换专精（tank / heal / dps / random 也行） |
| give leader | 让它把队长还给你 |
| release | 对已经死亡的机器人说，让它释放尸体 |
| help | 打出完整命令表 |

**注意：机器人必须在你的队伍里。** 不在队里时只会回应少数几条命令。

## 三、副本、团本、战场、竞技场

### 副本

先 lfg bot tank / lfg bot heal 组好队再走进去，或者直接用**随机副本**排队——机器人也会排队，会帮你把队伍补齐。

进去之后不用一直盯着：机器人会读副本里敌人在放什么技能，自己打断、自己躲。几个常用技巧：

- **谁开怪**：默认你开。想让机器人坦克自己开，/w 它 nc +coa auto pull（nc -coa auto pull 取消）。
- **标记集火**：/w 它 rti skull 让它把骷髅设为目标；co +mark rti 让它老是打被标记的目标（co -mark rti 取消）。
- **重点治疗**：/w 治疗 focus heal +名字 优先奶某个人，focus heal clear 恢复正常。
- **跑火车**：输出机器人会去打那些跑去搬救兵的怪，不会让它们把下一波引过来。

### 团本

一条命令补满整个团，职业搭配是算好的：

```
.playerbots coa raid 10
.playerbots coa raid 25
```

25 人默认 3 坦克 6 治疗，也可以自己定：.playerbots coa raid 25 2 5（人数 坦克 治疗）。

普通玩家有冷却：每个人 **30 分钟**一次，且全服同时最多 **5** 个玩家开的机器人团；GM 无限制。

### 战场与竞技场

机器人会自己排战场，竞技场也不是站一排送：开门前各就各位、会用视线卡位、该风筝就风筝、会集火、会帮被集火的队友拆火、会驱散对方增益（竞技场里 30 码内能看到的敌方玩家也驱，优先自己的目标，一个人管一个增益）。

## 四、装备与拾取

招募来的机器人按等级已经穿好了一身。之后：

- 它们自己捡到的升级会**自己换上**（默认要比身上的明显好，10% 以上）；
- 你可以直接交易给它，或者在插件里把物品拖到它的角色卡上；
- autogear 让它按服务器允许的品质重配一身（服务器可以整体关掉这条命令）；
- repair / sell / bank / trainer learn（要先选中训练师）处理修装、卖店、存银行、学技能。

## 五、用你自己的小号当机器人

你的其它角色可以由机器人 AI 驱动跟你一起玩，装备、等级、背包都是**你自己的**：

```
.playerbots bot add <名字>      把某个小号叫来
.playerbots bot list            看当前叫了谁
.playerbots bot remove <名字>   让它回去
.playerbots bot addaccount      把绑定账号上的角色都叫来
```

插件里的“小号”面板（/sbl alts）能看到所有能叫的角色、经验条、保存好的队伍和已绑定的账号。

### 绑定第二个账号

```
.playerbots account setKey <密钥>     在被绑定的账号上执行
.playerbots account link <账号名>     在主账号上执行
.playerbots account linkedAccounts    看已绑定的账号
.playerbots account unlink <账号名>   解绑
```

## 六、GM 命令（自己开服 / 有 GM 权限）

```
.account set gmlevel <账号> 3 -1
```

重新登录后生效。

| 命令 | 作用 |
| --- | --- |
| .playerbots coa tank\|heal\|dps | 按你的等级造一个对应位置的机器人（装备天赋一起），直接传送到你身边 |
| .playerbots coa heal sun cleric | 同上，但指定职业 |
| .playerbots coa raid 25 3 6 | 补满团（GM 无冷却、无数量限制） |
| .playerbots coa regear [等级] | 把该等级以上的随机机器人按当前配置重新配装（默认 60） |
| .playerbots bot addclass <职业> | 造一个指定职业的机器人 |
| .playerbots bot self | 把你自己的角色当机器人来驱动 |
| .playerbots rndbot stats | 看随机机器人整体状态 |
| .playerbots rndbot teleport | 把随机机器人按等级送到对应地图 |
| .playerbots rndbot grind | 让它们去打怪 |
| .playerbots rndbot init | 重做等级、装备、天赋 |
| .playerbots rndbot levelup | 给它们升一级 |

**两个字的名字**：机器人名字是「名 + Bot」。核心命令里凡是要填玩家名的地方（.summon、.appear）会在空格处截断，加引号也没用——先选中它再用命令，或者 Shift 点它的名字发玩家链接。

## 七、人口与等级（开服设置）

```
AiPlayerbot.RandomBotMinLevel = 1
AiPlayerbot.RandomBotMaxLevel = 60
```

机器人不会超出这个等级范围。**最大值低于你自己的等级时，永远没有机器人能达到你。**

等级分布默认按区间摊开并定期重新平衡；一个人玩、总觉得身边没人时，让机器人往你身边聚：

```
AiPlayerbot.LevelBrackets.Dynamic.UseDynamicDistribution = 1
AiPlayerbot.LevelBrackets.Dynamic.RealPlayerWeight = 10
```

权重 1.0 是轻轻推一下，3.0 比较明显，**单机推荐 10～15**。

职业与种族：**保持** AiPlayerbot.CoaClassesOnly = 1（只生成 21 个 CoA 职业）。改成 0 会生成九种玩家建不出来的 WotLK 职业，那些机器人没有 CoA 技能、没有专精、循环表也是空的。

已经生成的机器人不会改职业/种族，要变只能重建池子：

```
AiPlayerbot.DeleteRandomBotAccounts = 1   → 启动 worldserver，等它跑完
AiPlayerbot.DeleteRandomBotAccounts = 0   → 再启动一次
```

## 八、常用配置（configs\modules\playerbots.conf）

| 配置 | 作用 |
| --- | --- |
| AiPlayerbot.CoaLfgBots | lfg bot 系统开关（默认开） |
| AiPlayerbot.CoaLfgChannels | 监听哪些频道 |
| AiPlayerbot.CoaLfgTankOffers / HealOffers / DpsOffers | 每个位置回应几个（2 / 2 / 3，最多 5） |
| AiPlayerbot.CoaLfgLevelRange | 允许的等级差（2） |
| AiPlayerbot.CoaLfgOfferMinutes | 邀请有效期（2 分钟） |
| AiPlayerbot.CoaRaidPlayerMax / CoaRaidPlayerCooldown | 玩家开团上限（5）/ 冷却（30 分钟） |
| AiPlayerbot.AutoEquipUpgradeLoot / EquipUpgradeThreshold | 自己换装（开，1.1 倍门槛） |
| AiPlayerbot.AutoGearCommand / AutoGearCommandAltBots | autogear 命令开关（设 0 = 只穿自己捡的） |
| AiPlayerbot.BotAutologin | 小号跟你一起登录 |
| AiPlayerbot.KeepAltsInGroup | 你离队时小号是否留在队里 |
| AiPlayerbot.MaxAddedBots | 一个玩家最多带几个机器人 |

大部分改完 .reload config 就生效；涉及“怎么生成机器人”的（职业、种族、等级范围）要重建机器人池。

## 九、出问题了先看这里

| 现象 | 常见原因 |
| --- | --- |
| 改的配置老是变回去 | 启动器每次启动会重新生成 worldserver.conf——要改模板（Settings\ 里的那份），别改生成出来的 |
| lfg bot 没人理 | 频道不在 CoaLfgChannels 里，或附近没有等级差在 CoaLfgLevelRange 内的空闲机器人 |
| 机器人等级永远追不上你 | RandomBotMaxLevel 比你的等级低 |
| 身边看不到机器人 | 动态分布没开（看第七节） |
| 命令完全没反应 | 你的版本比命令旧；先只打 .playerbots 看它输出了什么 |
| 某个机器人不理你 | 它不在你的队伍里 |

---

以上内容来自 mod-playerbots 官方玩家指南（zyth45.github.io/mod-playerbots），已按本服实际情况整理。
""";
}