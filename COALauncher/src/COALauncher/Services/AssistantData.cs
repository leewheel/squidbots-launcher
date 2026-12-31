using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;

namespace COALauncher.Services;

/// <summary>
/// COA小助手内置数据的释放器：exe 内嵌 assistant.tar（keyset / classes / spell_names / rotations_coa\*.INI），
/// 首次运行（或包内数据缺失/落后）时释放到包内 assistant\ —— 与 StormLib 的 native 释放同一套思路，
/// 单文件发布不依赖 Content 落地；释放后玩家可自行往 assistant\rotations_coa 加循环，重进不会覆盖。
/// 作者：吃吃 QQ：445919061
/// </summary>
//By leewheel 20261229
public static class AssistantData
{
    private const string ResourceName = "COALauncher.Assistant.data.tar";
    private static readonly object Gate = new();
    private static string _dir;

    /// <summary>
    /// By leewheel 20261231 内置数据版本：每次启动器更新了内置循环/键位/插件时必须递增，
    /// 落地目录 .version 不一致就会整体重释放（tar 不含 my_cycles，玩家自建循环不受影响）。
    /// </summary>
    public const string DataVersion = "202612311100";

    /// <summary>释放并返回数据目录（exe 旁 assistant\）；失败返回 null。</summary>
    public static string EnsureDir(AppLog log)
    {
        lock (Gate)
        {
            if (_dir != null && Directory.Exists(_dir)) return _dir;
            try
            {
                var appDir = Path.GetDirectoryName(Environment.ProcessPath)
                             ?? AppDomain.CurrentDomain.BaseDirectory;
                var dir = Path.Combine(appDir, "assistant");

                //By leewheel 20261230 拆成两个就位判断：
                //  主体数据（json / 循环 / 图标）已就位就绝不重解包（玩家可能改过循环）；
                //  插件目录（Interface\AddOns\CoAAssistant）缺失时单独补齐，不动其它文件。
                //  旧版 tar 里没有插件，老包释放过的 assistant\ 就靠这条自动补上。
                //By leewheel 20261231 增加版本标记：启动器更新内置数据（DataVersion 递增）后，
                //  老用户落地目录整体重释放到新版，不再停在旧数据（tar 无 my_cycles，玩家自建循环不受影响）。
                var marker = Path.Combine(dir, ".version");
                var needUpgrade = !File.Exists(marker) || File.ReadAllText(marker).Trim() != DataVersion;
                var needMain = !IsReady(dir) || needUpgrade;
                var needAddon = !IsAddonReady(dir) || needUpgrade;
                if (!needMain && !needAddon)
                {
                    _dir = dir;
                    return dir;
                }

                var asm = Assembly.GetExecutingAssembly();
                using var st = asm.GetManifestResourceStream(ResourceName)
                    ?? throw new InvalidOperationException("启动器内置的小助手数据资源缺失（" + ResourceName + "）。");
                using var ms = new MemoryStream();
                st.CopyTo(ms);
                var tar = ms.ToArray();

                int files = 0, dirs = 0;
                foreach (var (rel, data) in Untar(tar))
                {
                    // 只允许包内相对路径，杜绝 ../ 穿越
                    var safe = rel.Replace('\\', '/').TrimStart('/');
                    if (safe.Contains("../") || safe.StartsWith("..")) continue;
                    var isAddon = safe.StartsWith("Interface/", StringComparison.OrdinalIgnoreCase);
                    // 主体已就位时只补插件目录
                    if (!needMain && !isAddon) continue;
                    var target = Path.Combine(dir, safe.Replace('/', Path.DirectorySeparatorChar));
                    if (data == null) { Directory.CreateDirectory(target); dirs++; continue; }
                    Directory.CreateDirectory(Path.GetDirectoryName(target));
                    File.WriteAllBytes(target, data);
                    files++;
                }
                Directory.CreateDirectory(dir);
                //By leewheel 20261231 写版本标记（供下次判断是否需要随启动器升级重释放）
                try { File.WriteAllText(marker, DataVersion); } catch { }
                _dir = dir;
                log?.Info(needUpgrade && IsReady(dir)
                    ? $"小助手内置数据已更新到 {DataVersion}（覆盖内置循环/键位/插件；你的 my_cycles 自建循环不受影响）"
                    : $"小助手数据已释放到 {dir}（{files} 个文件 / {dirs} 个目录）");
                return dir;
            }
            catch (Exception ex)
            {
                log?.Warn("小助手数据释放失败：" + ex.Message);
                return null;
            }
        }
    }

    /// <summary>数据是否已就位：三个 json + 至少一个循环 INI。</summary>
    private static bool IsReady(string dir)
    {
        try
        {
            if (!File.Exists(Path.Combine(dir, "keyset_coa.json"))) return false;
            if (!File.Exists(Path.Combine(dir, "classes_coa.json"))) return false;
            if (!File.Exists(Path.Combine(dir, "spell_names_coa.json"))) return false;
            var rot = Path.Combine(dir, "rotations_coa");
            if (!(Directory.Exists(rot) && Directory.EnumerateFiles(rot, "*.INI", SearchOption.AllDirectories).Any())) return false;
            // 20261229 职业/循环列表图标（class_icons\<TOKEN>.png），老包释放过但没图标时也要补
            var icons = Path.Combine(dir, "class_icons");
            return Directory.Exists(icons) && Directory.EnumerateFiles(icons, "*.png").Any();
        }
        catch { return false; }
    }

    /// <summary>
    ///By leewheel 20261230 客户端插件是否已就位（Interface\AddOns\CoAAssistant）。
    /// 部署插件读的就是这里，缺了会弹「缺插件资源」，所以必须纳入就位判断。
    /// </summary>
    private static bool IsAddonReady(string dir)
    {
        try
        {
            var addon = Path.Combine(dir, "Interface", "AddOns", "CoAAssistant");
            return File.Exists(Path.Combine(addon, "CoAAssistant.toc"))
                && File.Exists(Path.Combine(addon, "CoAAssistant.lua"));
        }
        catch { return false; }
    }

    /// <summary>解 USTAR/GNU tar：目录返回 (rel, null)，文件返回 (rel, bytes)。off 始终是字节偏移。</summary>
    private static IEnumerable<(string Rel, byte[] Data)> Untar(byte[] tar)
    {
        const int BlockSize = 512;
        long off = 0;
        while (off + BlockSize <= tar.Length)
        {
            var blk = new byte[BlockSize];
            Array.Copy(tar, off, blk, 0, BlockSize);
            // 连续空块 = 结束标记
            if (blk.All(b => b == 0)) break;

            var name = ReadString(blk, 0, 100);
            if (name.Length == 0) { off += BlockSize; continue; }
            // 前缀（GNU 长名）与 name 拼接
            var prefix = ReadString(blk, 345, 155);
            if (prefix.Length > 0) name = prefix + "/" + name;

            var size = ReadOctal(blk, 124, 12);
            var typeFlag = (char)blk[156];

            // 路径里的 \0 截断
            var z = name.IndexOf('\0');
            if (z >= 0) name = name[..z];

            bool isDir = typeFlag == '5' || name.EndsWith("/");
            yield return (name.Replace('\\', '/').TrimEnd('/'), isDir ? null : ReadBytes(tar, off + BlockSize, size));

            // 数据按 512 对齐；块头本身也算一个块
            off += BlockSize + ((size + BlockSize - 1) / BlockSize) * BlockSize;
        }
    }

    private static string ReadString(byte[] blk, int start, int len)
    {
        var raw = new byte[len];
        Array.Copy(blk, start, raw, 0, len);
        var z = Array.IndexOf(raw, (byte)0);
        if (z >= 0) Array.Resize(ref raw, z);
        return Encoding.UTF8.GetString(raw);
    }

    private static int ReadOctal(byte[] blk, int start, int len)
    {
        var s = ReadString(blk, start, len).Trim().TrimStart('\0');
        // tar 的 size/mode 是八进制（前导零 + NUL 填充），必须按 base 8 解
        if (s.Length == 0) return 0;
        try { return Convert.ToInt32(s, 8); }
        catch { return 0; }
    }

    private static byte[] ReadBytes(byte[] tar, long start, int size)
    {
        if (size <= 0 || start + size > tar.Length) return Array.Empty<byte>();
        var data = new byte[size];
        Array.Copy(tar, start, data, 0, size);
        return data;
    }
}