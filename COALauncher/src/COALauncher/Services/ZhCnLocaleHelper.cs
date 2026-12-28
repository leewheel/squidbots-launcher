using System;
using System.IO;
using System.Linq;

namespace COALauncher.Services
{
    /// <summary>
    /// By leewheel 20261228 中文 64 位客户端启动兜底：
    /// 当 Config.wtf 为 zhCN 时，客户端要求 Data\zhCN\ 下存在 locale-zhCN.MPQ 与 speech-zhCN.MPQ。
    /// 若本机只有 Data\zhCN.disabled 或 Data.old\zhCN，或只有 enUS 包，则在本地自动复制补齐所需基础档（零额外下载）。
    /// 注意：绝不生成或搬运 patch-zhCN*.MPQ（旧 12 月补丁包内 Lua 会让新版 GlueXML 卡在 TrialConvert）。
    /// </summary>
    public static class ZhCnLocaleHelper
    {
        public static void EnsureZhCnArchives(string clientRoot, AppLog log)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(clientRoot) || !Directory.Exists(clientRoot)) return;
                var data = Path.Combine(clientRoot, "Data");
                if (!Directory.Exists(data)) return;

                var zhcn = Path.Combine(data, "zhCN");
                Directory.CreateDirectory(zhcn);

                var legacyDirs = new[]
                {
                    Path.Combine(data, "zhCN.disabled"),
                    Path.Combine(clientRoot, "Data.old", "zhCN"),
                    Path.Combine(clientRoot, "Data.old", "zhCN.disabled"),
                };
                var enusDir = Path.Combine(data, "enUS");

                string FromLegacy(string name) =>
                    legacyDirs.Select(d => Path.Combine(d, name)).FirstOrDefault(File.Exists);

                string FromEnUS(string enName)
                {
                    var p = Path.Combine(enusDir, enName);
                    return File.Exists(p) ? p : null;
                }

                // 1) locale-zhCN.MPQ（必需）：优先旧中文目录原包；没有则用 enUS locale 复制兜底（实测保持 zhCN 并正常加载）
                CopyIfMissing(
                    Path.Combine(zhcn, "locale-zhCN.MPQ"),
                    log,
                    FromLegacy("locale-zhCN.MPQ"),
                    FromEnUS("locale-enUS.MPQ"));

                // 2) 语音包（3 个）：zhCN.disabled 里的中文语音经实测与 enUS 语音 MD5 完全一致，直接用 enUS 语音复制最稳
                foreach (var stem in new[] { "speech", "expansion-speech", "lichking-speech" })
                {
                    CopyIfMissing(
                        Path.Combine(zhcn, stem + "-zhCN.MPQ"),
                        log,
                        FromEnUS(stem + "-enUS.MPQ"),
                        FromLegacy(stem + "-zhCN.MPQ"));
                }

                // 3) expansion/lichking locale（可选）：本机已证实 zhCN 与 enUS 文件 MD5 完全相同
                foreach (var stem in new[] { "expansion-locale", "lichking-locale" })
                {
                    CopyIfMissing(
                        Path.Combine(zhcn, stem + "-zhCN.MPQ"),
                        log,
                        FromLegacy(stem + "-zhCN.MPQ"),
                        FromEnUS(stem + "-enUS.MPQ"));
                }
            }
            catch (Exception ex)
            {
                try { log?.Warn("中文语言目录补齐跳过：" + ex.Message); } catch { }
            }
        }

        private static void CopyIfMissing(string target, AppLog log, params string[] sources)
        {
            if (File.Exists(target)) return;
            foreach (var src in sources)
            {
                if (string.IsNullOrWhiteSpace(src) || !File.Exists(src)) continue;
                File.Copy(src, target, false);
                log?.Info($"已本地生成 {target}（来源 {src}）");
                return;
            }
        }
    }
}
