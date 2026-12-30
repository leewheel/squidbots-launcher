using System;
using System.IO;

namespace COALauncher.Services;

//By leewheel 20261214 路径解析：整合包放在任何盘、任何目录名都能用（相对路径优先，绝对路径兼容）
public sealed class AppPaths
{
    public AppPaths()
    {
        //By leewheel 20261224 启动器根目录只认当前 exe 文件真实所在目录（单文件发布也不取临时解压目录，绝不认工作目录/旧绝对路径）
        AppDir = (System.IO.Path.GetDirectoryName(Environment.ProcessPath) ?? AppDomain.CurrentDomain.BaseDirectory).TrimEnd('\\');
        DataDir = ResolveDataDir();
        SettingsFile = Path.Combine(DataDir, "launcher-settings.json");
        LogDir = Path.Combine(DataDir, "logs");
        Directory.CreateDirectory(LogDir);
        CredentialDir = ResolveCredentialDir();
        Directory.CreateDirectory(CredentialDir);
    }

    public string AppDir { get; }
    public string DataDir { get; }
    public string SettingsFile { get; }
    public string LogDir { get; }

    /// <summary>
    /// 加密凭证（查询码 / 本机密钥）存放目录 —— 整合包的 Server\configs。
    /// 老大明确要求放这里；文件本身是 AES 密文，记事本打开看不到内容。
    /// 找不到 Server 目录（纯启动器单独跑）时退回 DataDir，保证不会写失败。
    /// </summary>
    public string CredentialDir { get; }

    private string ResolveCredentialDir()
    {
        try
        {
            var serverConfigs = Path.Combine(PackRoot, "Server", "configs");
            Directory.CreateDirectory(serverConfigs);
            var probe = Path.Combine(serverConfigs, ".write-test");
            File.WriteAllText(probe, "ok");
            File.Delete(probe);
            return serverConfigs;
        }
        catch
        {
            return DataDir;
        }
    }

    public string ClientDir { get; set; }
    public string ServerDir { get; set; }

    // 启动器目录 → 整合包根（找到同时含 Server 或 Client 的那一层）
    public string PackRoot
    {
        get
        {
            var dir = new DirectoryInfo(AppDir);
            for (var i = 0; i < 3 && dir != null; i++, dir = dir.Parent)
            {
                if (Directory.Exists(Path.Combine(dir.FullName, "Server")) || Directory.Exists(Path.Combine(dir.FullName, "Client")))
                    return dir.FullName;
            }
            return AppDir;
        }
    }

    private string ResolveDataDir()
    {
        //By leewheel 20261214 便携优先：整合包目录可写就把设置放在包内 configs，换机/换盘跟着走
        try
        {
            var portable = Path.Combine(AppDir, "configs");
            Directory.CreateDirectory(portable);
            var probe = Path.Combine(portable, ".write-test");
            File.WriteAllText(probe, "ok");
            File.Delete(probe);
            return portable;
        }
        catch
        {
            var local = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "COALauncher");
            Directory.CreateDirectory(local);
            return local;
        }
    }

    /// <summary>服务端根：统一纠偏到真正含 mysql\bin\mysqld.exe 或 worldserver.exe 的那一层。</summary>
    public static string NormalizeServerRoot(string root)
    {
        if (string.IsNullOrWhiteSpace(root)) return "";
        var full = Path.GetFullPath(root);
        bool HasMysqld(string dir) => File.Exists(Path.Combine(dir, "mysql", "bin", "mysqld.exe"));
        bool HasWorld(string dir) => File.Exists(Path.Combine(dir, "worldserver.exe")) || File.Exists(Path.Combine(dir, "Core", "worldserver.exe"));
        if (HasMysqld(full) || HasWorld(full)) return full;
        var inner = Path.Combine(full, "Server");
        if (Directory.Exists(inner) && (HasMysqld(inner) || HasWorld(inner))) return inner;
        return full;
    }

    public static string ServerDirIn(string packRoot)
    {
        foreach (var dir in new[] { Path.Combine(packRoot, "Server"), packRoot })
        {
            if (!Directory.Exists(dir)) continue;
            if (File.Exists(Path.Combine(dir, "mysql", "bin", "mysqld.exe")) || File.Exists(Path.Combine(dir, "worldserver.exe")))
                return dir;
        }
        return Path.Combine(packRoot, "Server");
    }

    public static bool LooksLikeClient(string dir)
    {
        if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir)) return false;
        return Directory.Exists(Path.Combine(dir, "Data"))
               || File.Exists(Path.Combine(dir, "Ascension.exe"))
               || File.Exists(Path.Combine(dir, "Wow.exe"))
               || File.Exists(Path.Combine(dir, "Wow-64.exe"));
    }
}