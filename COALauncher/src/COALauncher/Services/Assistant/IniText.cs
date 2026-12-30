using System;
using System.IO;
using System.Text;

namespace COALauncher.Services.Assistant;

//By leewheel 20261230 循环 INI 的文本读写（编码兼容原版小助手）。
//  原版读：gbk → utf-8 → gb18030（engine/coa_engine.py read_text）
//  原版写（循环编辑器保存）：gb18030（gui/coa_qt.py do_save）
//  内置循环 INI 是 UTF-8，玩家用编辑器另存出来的是 GB18030 —— 两种都必须能读，
//  否则编辑器一改中文技能名，下次加载就乱码。
public static class IniText
{
    static IniText()
    {
        try { Encoding.RegisterProvider(CodePagesEncodingProvider.Instance); } catch { }
    }

    public static Encoding Gb18030
    {
        get
        {
            try { return Encoding.GetEncoding("gb18030"); }
            catch { return Encoding.UTF8; }   // 极端情况下退回 UTF-8，别把编辑器搞崩
        }
    }

    /// <summary>解码：有 BOM 按 BOM；否则先严格 UTF-8，失败退 GB18030（与原版容错一致）。</summary>
    public static string Decode(byte[] raw)
    {
        if (raw == null || raw.Length == 0) return "";
        if (raw.Length >= 3 && raw[0] == 0xEF && raw[1] == 0xBB && raw[2] == 0xBF)
            return Encoding.UTF8.GetString(raw, 3, raw.Length - 3);
        try
        {
            var strict = new UTF8Encoding(false, true);
            return strict.GetString(raw);
        }
        catch
        {
            try { return Gb18030.GetString(raw); }
            catch { return Encoding.UTF8.GetString(raw); }
        }
    }

    public static string Read(string path)
    {
        if (string.IsNullOrEmpty(path) || !File.Exists(path)) return "";
        return Decode(File.ReadAllBytes(path));
    }

    public static byte[] EncodeGb18030(string text) => Gb18030.GetBytes(text ?? "");

    /// <summary>按原版编辑器口径写盘：GB18030（先写临时文件再替换，写一半断电不毁原循环）。</summary>
    public static void WriteGb18030(string path, string text)
    {
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        var tmp = path + ".tmp";
        File.WriteAllBytes(tmp, EncodeGb18030(text));
        File.Move(tmp, path, overwrite: true);
    }
}
