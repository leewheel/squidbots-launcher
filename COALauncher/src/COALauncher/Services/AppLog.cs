using System;
using System.IO;
using System.Text;

namespace COALauncher.Services;

//By leewheel 20261214 运行日志：写 <数据目录>\logs\launcher.log，界面同步显示
public sealed class AppLog
{
    private readonly object _gate = new();
    private readonly string _file;

    public AppLog(string dir)
    {
        Directory.CreateDirectory(dir);
        _file = Path.Combine(dir, "launcher.log");
        try
        {
            if (File.Exists(_file) && new FileInfo(_file).Length > 4 * 1024 * 1024)
                File.Move(_file, _file + ".1", true);
        }
        catch { }
    }

    public event Action<string> Line;

    public void Info(string message) => Write("信息", message);
    public void Warn(string message) => Write("警告", message);
    public void Error(string message) => Write("错误", message);

    public void Write(string level, string message)
    {
        var line = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] [{level}] {message}";
        lock (_gate)
        {
            try { File.AppendAllText(_file, line + Environment.NewLine, Encoding.UTF8); } catch { }
        }
        try { Line?.Invoke(line); } catch { }
    }
}