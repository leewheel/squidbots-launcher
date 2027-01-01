//By leewheel 20261227 参考 G:\WOW-COA\MPQEditor 的注入/核验/修复实现（MpqArchiveService.CommitEdits + ArchiveMaintenance.Verify/Repair/Rebuild）
// 所有写操作走 libmpq 事务（update_begin → add/replace → compact → commit，失败 abort，私有副本原子替换，绝不原地写坏目标档）。
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace COALauncher.Services.Mpq;

public sealed class LibMpqInjectResult
{
    public int Total;
    public int Replaced;
    public int Added;
    public int Verified;
    public bool Repaired;
    public string Message => $"条目 {Total}（覆盖 {Replaced}/新增 {Added}），字节回读核验 {Verified} 条通过" + (Repaired ? "（自动修复后通过）" : "");
}

public static class LibMpqUpdater
{
    private static readonly string[] SystemNames = { "(listfile)", "(attributes)", "(signature)", "(user data)" };

    private sealed class ArchiveSnapshot
    {
        public HashSet<string> KnownNames = new(StringComparer.OrdinalIgnoreCase);
        public List<(uint Index, string Name, bool Known)> LiveBlocks = new();
        public uint Version;
    }

    /// <summary>只读打开并枚举有效块：listfile 候选名 + 调用方候选名 → file_number 反查块号（MPQEditor Enumerate 同款逻辑）。</summary>
    private static ArchiveSnapshot ReadSnapshot(string path, IEnumerable<string> extraCandidates = null)
    {
        LibMpqNative.EnsureLoaded();
        LibMpqNative.ThrowIfFailed(LibMpqNative.libmpq__archive_open(out var h, path, -1), $"打开归档 {Path.GetFileName(path)}");
        try
        {
            var snap = new ArchiveSnapshot();
            LibMpqNative.libmpq__archive_version(h, out var ver);
            snap.Version = ver;
            LibMpqNative.ThrowIfFailed(LibMpqNative.libmpq__archive_files(h, out uint count), "读取条目数量");
            var candidates = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            void AddName(string raw)
            {
                if (string.IsNullOrWhiteSpace(raw)) return;
                var name = raw.Trim().Trim('\0').Replace('/', '\\');
                if (name.Length > 0 && seen.Add(name)) candidates.Add(name);
            }
            foreach (var sys in SystemNames) AddName(sys);
            if (LibMpqNative.libmpq__file_number(h, "(listfile)", out uint lnum) == 0)
            {
                var bytes = ReadByNumber(h, lnum, 16 * 1024 * 1024);
                if (bytes != null)
                {
                    var text = Encoding.UTF8.GetString(bytes);
                    if (text.Contains('\uFFFD')) text = Encoding.Default.GetString(bytes);
                    foreach (var line in text.Split('\n')) AddName(line);
                }
            }
            if (extraCandidates != null) foreach (var name in extraCandidates) AddName(name);

            var numberToName = new Dictionary<uint, string>();
            foreach (var name in candidates)
            {
                if (LibMpqNative.libmpq__file_number(h, name, out uint num) != 0 || num >= count) continue;
                if (!numberToName.ContainsKey(num)) numberToName[num] = name;
            }
            foreach (var kv in numberToName) snap.KnownNames.Add(kv.Value);

            for (uint i = 0; i < count; i++)
            {
                if (LibMpqNative.libmpq__file_flags(h, i, out uint flags) != 0) continue;
                var f = (MpqFileFlags)flags;
                if (!f.HasFlag(MpqFileFlags.Exists) || f.HasFlag(MpqFileFlags.DeleteMarker)) continue;
                var named = numberToName.TryGetValue(i, out var nm);
                snap.LiveBlocks.Add((i, named ? nm : null, named));
            }
            return snap;
        }
        finally { LibMpqNative.libmpq__archive_close(h); }
    }

    private static byte[] ReadByNumber(IntPtr h, uint number, long maxBytes)
    {
        if (LibMpqNative.libmpq__file_size_unpacked(h, number, out long size) != 0 || size > maxBytes) return null;
        if (size == 0) return Array.Empty<byte>();
        IntPtr buf = Marshal.AllocHGlobal((IntPtr)size);
        try
        {
            int rc = LibMpqNative.libmpq__file_read(h, number, buf, size, out long got);
            if (rc != 0) return null;
            var result = new byte[got];
            Marshal.Copy(buf, result, 0, (int)got);
            return result;
        }
        finally { Marshal.FreeHGlobal(buf); }
    }

    /// <summary>
    /// 注入 sourceDir 下全部文件到 archivePath（目录相对路径即档内路径），随后逐条字节回读核验，
    /// 再用 StormLib（客户端实际使用的库）交叉打开抽检；不通过则自动 Repair/Rebuild 后重试一次。
    /// </summary>
    public static LibMpqInjectResult InjectAndVerify(string archivePath, string sourceDir,
        Action<int, int, string> progress, CancellationToken token, Action<string> log = null)
    {
        if (!File.Exists(archivePath)) throw new InvalidOperationException("目标 MPQ 不存在：" + archivePath);
        var items = new List<(string ArcName, string DiskFile)>();
        foreach (var f in Directory.EnumerateFiles(sourceDir, "*", SearchOption.AllDirectories))
            items.Add((Path.GetRelativePath(sourceDir, f).Replace('/', '\\'), f));

        var result = new LibMpqInjectResult { Total = items.Count };
        Exception lastError = null;
        for (int attempt = 0; attempt < 2; attempt++)
        {
            try
            {
                if (attempt > 0)
                {
                    log?.Invoke($"归档 {Path.GetFileName(archivePath)} 校验未通过，执行自动修复重建（{lastError?.Message}）…");
                    Repair(archivePath, log);
                    result.Repaired = true;
                }
                DoTransactionInject(archivePath, items, progress, token, result, log);
                VerifyReadback(archivePath, items, token, progress);
                CrossCheckStormLib(archivePath, items, token);
                result.Verified = items.Count;
                return result;
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) { lastError = ex; }
        }
        throw new InvalidOperationException($"补丁档 {Path.GetFileName(archivePath)} 注入与修复后仍未通过核验：{lastError?.Message}");
    }

    /// <summary>
    /// 批量注入走 MPQEditor 的 ArchiveMaintenance.Rebuild 流式重建方法（writer_begin/write/finish）：
    /// 实测 libmpq 的 update_add/replace_path 每次调用都会整档重建 working 副本（O(N²)，300 条要 152 秒），
    /// 而流式 writer 逐条只写一次，复杂度 O(N)，并天然得到干净无空洞的新档。先写临时文件，复核通过再原子替换原档。
    /// </summary>
    private static void DoTransactionInject(string archivePath, List<(string ArcName, string DiskFile)> items,
        Action<int, int, string> progress, CancellationToken token, LibMpqInjectResult result, Action<string> log)
    {
        // 两条路径均来自 MPQEditor，按实测代价选优（实弹数据）：
        //  · update 增量事务每次写一条要原子拷贝一次原档（187MB 档实测 ~0.5s/条）→ 适合改动条数少的档；
        //  · Rebuild 流式合并重建只写一遍，但需处理全部旧条目（4640 条实测 13s，而 76204 块的 patch-I 要几十分钟）
        //    → 适合待改条目多且原档总块数适中的档。
        // 实测：update 增量事务在大档上会保留旧块垃圾（patch-I 355MB 膨胀到 2.4GB）且每次拷贝越来越慢；
        // 而流式合并重建经并行预解压优化后既紧凑又够快。因此除极小改动外一律走流式合并重建。
        var snap = ReadSnapshot(archivePath, items.Select(i => i.ArcName));
        int unknownBlocks = snap.LiveBlocks.Count(b => !b.Known);
        if (unknownBlocks > 0)
            log?.Invoke($"{Path.GetFileName(archivePath)} 含 {unknownBlocks} 个 listfile 未登记块，改用增量事务保留未知条目");
        if (unknownBlocks > 0 || (items.Count <= 5 && snap.LiveBlocks.Count <= 5000))
        {
            log?.Invoke($"{Path.GetFileName(archivePath)} 选择增量事务（改 {items.Count} 条/原档 {snap.LiveBlocks.Count} 块）");
            DoSmallBatchUpdate(archivePath, items, progress, token, result, log);
        }
        else
        {
            log?.Invoke($"{Path.GetFileName(archivePath)} 选择流式合并重建（改 {items.Count} 条/原档 {snap.LiveBlocks.Count} 块）");
            DoStreamRebuildMerge(archivePath, items, progress, token, result, log);
        }
    }

    // MPQEditor MpqArchiveService.CommitEdits 原版移植：update_begin → add/replace → commit，失败 abort 回滚
    private static void DoSmallBatchUpdate(string archivePath, List<(string ArcName, string DiskFile)> items,
        Action<int, int, string> progress, CancellationToken token, LibMpqInjectResult result, Action<string> log)
    {
        var existing = ReadSnapshot(archivePath, items.Select(i => i.ArcName)).KnownNames;
        const int maxAttempts = 4;
        for (int attempt = 1; attempt <= maxAttempts; attempt++)
        {
            token.ThrowIfCancellationRequested();
            LibMpqNative.ThrowIfFailed(LibMpqNative.libmpq__update_begin(out IntPtr update, archivePath), "开启编辑事务");
            bool consumed = false;
            try
            {
                var opt = LibMpqNative.BuildFileOptions(MpqCompression.Zlib);
                result.Added = 0; result.Replaced = 0;
                for (int i = 0; i < items.Count; i++)
                {
                    token.ThrowIfCancellationRequested();
                    var (name, disk) = items[i];
                    progress?.Invoke(i + 1, items.Count, "事务写入 " + name);
                    //By leewheel 20270101 原生打不开源文件（杀软锁，bug_348）时退避为健壮副本再交给事务写入
                    string diskToUse = disk;
                    bool usedRobustCopy = false;
                    bool isExists = existing.Contains(name);
                    int rc = isExists ? LibMpqNative.libmpq__update_replace_path(update, name, disk, ref opt)
                                      : LibMpqNative.libmpq__update_add_path(update, name, disk, ref opt);
                    if (rc == MpqResult.ERROR_OPEN && TryRobustCopy(disk, name, out var tmpCopy, out _))
                    {
                        diskToUse = tmpCopy;
                        usedRobustCopy = true;
                        try
                        {
                            rc = isExists ? LibMpqNative.libmpq__update_replace_path(update, name, diskToUse, ref opt)
                                          : LibMpqNative.libmpq__update_add_path(update, name, diskToUse, ref opt);
                        }
                        finally { try { File.Delete(tmpCopy); } catch { } }
                    }
                    var ctx = usedRobustCopy ? "（健壮副本）" : "（源 " + disk + "）";
                    LibMpqNative.ThrowIfFailed(rc, $"写入条目 {name}{ctx}");
                    if (isExists) result.Replaced++; else result.Added++;
                }
                int rcCommit = LibMpqNative.libmpq__update_commit(update);
                consumed = true;
                LibMpqNative.ThrowIfFailed(rcCommit, "提交编辑事务");
                return;
            }
            catch (OperationCanceledException)
            {
                if (!consumed) { try { LibMpqNative.libmpq__update_abort(update); } catch { } }
                throw;
            }
            catch (Exception ex)
            {
                if (!consumed) { try { LibMpqNative.libmpq__update_abort(update); } catch { } }
                if (attempt >= maxAttempts) throw;
                log?.Invoke($"{Path.GetFileName(archivePath)} 提交重试 {attempt}/{maxAttempts - 1}：{ex.Message}");
                Thread.Sleep(attempt * 1200);
            }
        }
    }

    private static void DoStreamRebuildMerge(string archivePath, List<(string ArcName, string DiskFile)> items,
        Action<int, int, string> progress, CancellationToken token, LibMpqInjectResult result, Action<string> log)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var snap = ReadSnapshot(archivePath, items.Select(i => i.ArcName));
        int unknownBlocks = snap.LiveBlocks.Count(b => !b.Known);
        if (unknownBlocks > 0)
            throw new InvalidOperationException($"归档 {Path.GetFileName(archivePath)} 含 {unknownBlocks} 个 listfile 未登记块，拒绝流式重建以免静默丢失条目");
        var incoming = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (arc, disk) in items) incoming[arc] = disk;

        // 合并计划：先按源档现有条目顺序（同名用包内新文件覆盖），再追加包内新增的条目
        var plan = new List<(string Name, string DiskFile, uint SourceIndex, bool FromSource)>();
        var consumed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var seenBlockNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (idx, name, known) in snap.LiveBlocks)
        {
            if (!known || IsReserved(name)) continue;
            if (!seenBlockNames.Add(name)) continue; // 同名多 locale 只保留首个可读槽位
            if (incoming.TryGetValue(name, out var disk)) { plan.Add((name, disk, 0, false)); consumed.Add(name); result.Replaced++; }
            else plan.Add((name, null, idx, true));
        }
        foreach (var (arc, disk) in items)
            if (consumed.Add(arc)) { plan.Add((arc, disk, 0, false)); result.Added++; }

        var tmp = archivePath + ".libmpq-merge.tmp";
        if (File.Exists(tmp)) File.Delete(tmp);
        var create = new MpqArchiveCreateOptions
        {
            Version = 0, // MPQ v1：3.3.5 客户端 100% 兼容
            MaxFiles = (uint)(plan.Count + 64),
            SectorSize = 4096,
            Flags = LibMpqNative.CreateListfile | LibMpqNative.CreateCompressionExtended,
            Attributes = 0,
        };
        var opt = LibMpqNative.BuildFileOptions(MpqCompression.Zlib);
        IntPtr dst = IntPtr.Zero;
        IntPtr buf = IntPtr.Zero;
        try
        {
            LibMpqNative.ThrowIfFailed(LibMpqNative.libmpq__archive_create(out dst, tmp, ref create), "创建临时重建归档");
            const int BufSize = 1024 * 1024;
            buf = Marshal.AllocHGlobal(BufSize);

            int written = 0;
            const int WindowSize = 512;
            for (int start = 0; start < plan.Count; start += WindowSize)
                {
                    token.ThrowIfCancellationRequested();
                    int end = Math.Min(plan.Count, start + WindowSize);
                    // 本窗口内未变旧条目并行解压进内存（各自独立 archive 只读句柄，绝不跨线程共享句柄）
                    var windowData = new byte[end - start][];
                    // 每个并行工作线程持有独立 archive 只读句柄，窗口结束统一关闭回收
                    var localHandles = new System.Collections.Concurrent.ConcurrentQueue<IntPtr>();
                    {
                        var tl = new ThreadLocal<IntPtr>(() =>
                        {
                            LibMpqNative.ThrowIfFailed(LibMpqNative.libmpq__archive_open(out var h, archivePath, -1), "并行打开源档");
                            localHandles.Enqueue(h);
                            return h;
                        }, trackAllValues: false);
                        //By leewheel 20261228 并行句柄放 finally 关闭：任何异常/取消都不得漏关句柄（漏关会让后续替换原档自锁报“拒绝访问”）
                        try
                        {
                            Parallel.For(start, end, new ParallelOptions { MaxDegreeOfParallelism = 8, CancellationToken = token }, idx =>
                            {
                                var item = plan[idx];
                                if (!item.FromSource) return;
                                var h = tl.Value;
                                LibMpqNative.ThrowIfFailed(LibMpqNative.libmpq__file_size_unpacked(h, item.SourceIndex, out long size), "读取源条目大小");
                                if (size == 0) { windowData[idx - start] = Array.Empty<byte>(); return; }
                                var bytes = new byte[size];
                                var gch = GCHandle.Alloc(bytes, GCHandleType.Pinned);
                                try
                                {
                                    LibMpqNative.ThrowIfFailed(LibMpqNative.libmpq__file_read(h, item.SourceIndex, gch.AddrOfPinnedObject(), size, out long got), "并行读取源条目");
                                    if (got != size) throw new InvalidOperationException($"源条目读取长度不符 {item.Name}：{got} ≠ {size}");
                                }
                                finally { gch.Free(); }
                                windowData[idx - start] = bytes;
                            });
                        }
                        finally
                        {
                            while (localHandles.TryDequeue(out var h)) LibMpqNative.libmpq__archive_close(h);
                        }
                    }

                    // 主线程顺序写入本窗口（incoming 直接传文件路径，未变条目内存直写）
                    for (int k = start; k < end; k++)
                    {
                        var item = plan[k];
                        progress?.Invoke(k, plan.Count, item.FromSource ? $"重写未变条目 {item.Name}" : $"注入 {item.Name}");
                        if (item.FromSource)
                        {
                            var bytes = windowData[k - start] ?? Array.Empty<byte>();
                            if (bytes.Length == 0)
                            {
                                var g0 = GCHandle.Alloc(Array.Empty<byte>(), GCHandleType.Pinned);
                                try { LibMpqNative.ThrowIfFailed(LibMpqNative.libmpq__archive_add_data(dst, item.Name, g0.AddrOfPinnedObject(), 0, ref opt), "写入空条目 " + item.Name); }
                                finally { g0.Free(); }
                            }
                            else
                            {
                                var gch = GCHandle.Alloc(bytes, GCHandleType.Pinned);
                                try { LibMpqNative.ThrowIfFailed(LibMpqNative.libmpq__archive_add_data(dst, item.Name, gch.AddrOfPinnedObject(), bytes.Length, ref opt), "写入未变条目 " + item.Name); }
                                finally { gch.Free(); }
                            }
                            windowData[k - start] = null;
                        }
                        else
                        {
                            //By leewheel 20270101 先走原生流式注入（Spell.dbc 220MB 全量读内存不划算）；
                            //  原生打不开源文件（杀软锁，bug_348）时退避为健壮副本再注入，错误信息带源路径。
                            //End By leewheel
                            int rc = LibMpqNative.libmpq__archive_add_path(dst, item.Name, item.DiskFile, ref opt);
                            if (rc == MpqResult.ERROR_OPEN && TryRobustCopy(item.DiskFile, item.Name, out var tmpCopy, out _))
                            {
                                try
                                {
                                    LibMpqNative.ThrowIfFailed(LibMpqNative.libmpq__archive_add_path(dst, item.Name, tmpCopy, ref opt),
                                        "写入注入条目(健壮副本) " + item.Name);
                                }
                                finally { try { File.Delete(tmpCopy); } catch { } }
                            }
                            else
                            {
                                LibMpqNative.ThrowIfFailed(rc, "写入注入条目 " + item.Name + "（源 " + item.DiskFile + "）");
                            }
                        }
                        written++;
                    }
            }

            // 与 MPQEditor ArchiveMaintenance.Rebuild 一致：靠 CreateListfile 标志由库自动维护 (listfile)。

            LibMpqNative.ThrowIfFailed(LibMpqNative.libmpq__archive_close(dst), "收尾临时归档");
            dst = IntPtr.Zero;

            // 复核新档条目数后原子替换原档（任何异常原档不动）
            LibMpqNative.ThrowIfFailed(LibMpqNative.libmpq__archive_open(out var chk, tmp, -1), "复核临时归档");
            LibMpqNative.ThrowIfFailed(LibMpqNative.libmpq__archive_files(chk, out uint liveCount), "复核条目数");
            LibMpqNative.libmpq__archive_close(chk);
            if (liveCount < plan.Count) throw new InvalidOperationException($"临时归档条目数异常：{liveCount} < {plan.Count}");

            MoveWithRetry(tmp, archivePath);
            log?.Invoke($"{Path.GetFileName(archivePath)} 流式重建注入完成：{plan.Count} 条目（写入 {written}），耗时 {sw.Elapsed.TotalSeconds:F1}s");
        }
        catch
        {
            if (dst != IntPtr.Zero) { try { LibMpqNative.libmpq__archive_close(dst); } catch { } }
            try { File.Delete(tmp); } catch { }
            throw;
        }
        finally { if (buf != IntPtr.Zero) Marshal.FreeHGlobal(buf); }
    }

    private static byte[] managedChunk = new byte[1024 * 1024];

    private static long LibFileSize(IntPtr h, uint idx) =>
        LibMpqNative.libmpq__file_size_unpacked(h, idx, out long size) == 0 ? size : 0;

    private static void CopyStreamToWriter(IntPtr srcHandle, uint idx, IntPtr writer, IntPtr buf, int bufSize)
    {
        if (LibMpqNative.libmpq__stream_open(srcHandle, idx, out var st) != 0)
            throw new InvalidOperationException($"打开源条目流失败 #{idx}");
        try
        {
            long remain = LibFileSize(srcHandle, idx);
            while (remain > 0)
            {
                long want = Math.Min(bufSize, remain);
                LibMpqNative.ThrowIfFailed(LibMpqNative.libmpq__stream_read(st, buf, want, out long got), "读取源条目流");
                if (got <= 0) throw new InvalidOperationException("源条目流提前结束");
                LibMpqNative.ThrowIfFailed(LibMpqNative.libmpq__writer_write(writer, buf, got), "写入未变条目数据");
                remain -= got;
            }
        }
        finally { LibMpqNative.libmpq__stream_close(st); }
    }

    //By leewheel 20261228 清只读属性 + 8 次递增重试：原版 base/locale MPQ 常带只读属性，杀毒软件也会短暂锁新写文件导致 File.Move 报 Access to the path is denied
    private static void ClearReadOnly(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                var attr = File.GetAttributes(path);
                if ((attr & FileAttributes.ReadOnly) != 0)
                    File.SetAttributes(path, attr & ~FileAttributes.ReadOnly);
            }
        }
        catch { }
    }

    private static void MoveWithRetry(string from, string to)
    {
        Exception last = null;
        for (int i = 0; i < 8; i++)
        {
            try
            {
                ClearReadOnly(to);
                ClearReadOnly(from);
                File.Move(from, to, true);
                return;
            }
            catch (Exception ex) { last = ex; Thread.Sleep((i + 1) * 1500); }
        }
        throw new InvalidOperationException(
            $"替换补丁档 {Path.GetFileName(to)} 失败：{last?.Message}。请确认已完全退出游戏（含 Ascension.exe / MMgr64.exe）并稍等杀毒软件扫描结束后重试。", last);
    }

    //By leewheel 20270101 健壮注入源读取（bug_348）：玩家安装 12.31 包时 patch-ZZN.mpq 流式重建注入
    //  在原生 add_path 处报「无法打开文件(-1)」——解包出的源文件被杀毒软件/系统服务短暂独占锁定（两次重试
    //  都是新解压后立刻注入，撞同一把锁）；同一文件在开发机原生链路注入完全正常，数据本身无问题。
    //  策略：注入源读取改走托管 FileStream（FileShare.ReadWrite|Delete，容忍他人同时读），6 次递增退避重试；
    //  拿到的内容写到我们自己的临时副本再交给原生库，彻底绕开对原文件的锁依赖。错误信息带上源路径便于定位。
    //End By leewheel
    private static bool TryRobustCopy(string diskPath, string arcName, out string tmpCopy, out Exception lastError)
    {
        tmpCopy = null;
        lastError = null;
        for (int i = 0; i < 6; i++)
        {
            try
            {
                tmpCopy = Path.Combine(Path.GetTempPath(), "libmpq_in_" + Guid.NewGuid().ToString("N") + Path.GetExtension(diskPath));
                using (var src = new FileStream(diskPath, FileMode.Open, FileAccess.Read,
                    FileShare.Read | FileShare.ReadWrite | FileShare.Delete))
                using (var dstFs = new FileStream(tmpCopy, FileMode.Create, FileAccess.Write, FileShare.Read))
                {
                    src.CopyTo(dstFs);
                }
                return true;
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                lastError = ex;
                if (tmpCopy != null) { try { File.Delete(tmpCopy); } catch { } tmpCopy = null; }
                Thread.Sleep(400 * (i + 1));
            }
        }
        return false;
    }

    private static byte[] ReadAllBytesRobust(string path, string label, int maxAttempts = 6)
    {
        Exception last = null;
        for (int i = 0; i < maxAttempts; i++)
        {
            try
            {
                using var fs = new FileStream(path, FileMode.Open, FileAccess.Read,
                    FileShare.Read | FileShare.ReadWrite | FileShare.Delete);
                using var ms = new MemoryStream((int)Math.Min(fs.Length, int.MaxValue));
                fs.CopyTo(ms);
                return ms.ToArray();
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                last = ex;
                Thread.Sleep(400 * (i + 1));
            }
        }
        throw new InvalidOperationException($"读取注入源文件失败（重试 {maxAttempts} 次）：{label} ← {path}（可能被杀毒软件/其他程序锁定）：{last?.Message}", last);
    }

    /// <summary>硬核验：本次写入的每一条目都重新打开归档读回字节，与源文件逐字节比对。</summary>
    public static void VerifyReadback(string archivePath, List<(string ArcName, string DiskFile)> items,
        CancellationToken token, Action<int, int, string> progress = null)
    {
        LibMpqNative.EnsureLoaded();
        LibMpqNative.ThrowIfFailed(LibMpqNative.libmpq__archive_open(out var h, archivePath, -1), "核验时打开归档");
        try
        {
            for (int i = 0; i < items.Count; i++)
            {
                token.ThrowIfCancellationRequested();
                if (i % 200 == 0 || i == items.Count - 1) progress?.Invoke(i + 1, items.Count, $"回读核验 {items[i].ArcName}");
                var (name, disk) = items[i];
                if (LibMpqNative.libmpq__file_number(h, name, out uint num) != 0)
                    throw new InvalidOperationException($"回读核验失败：档内找不到条目 {name}");
                var expected = ReadAllBytesRobust(disk, name);
                var got = ReadByNumber(h, num, Math.Max(expected.Length, 256L * 1024 * 1024) + 1024);
                if (got == null || !got.AsSpan().SequenceEqual(expected))
                    throw new InvalidOperationException($"回读核验失败：{name} 字节不一致（期望 {expected.Length}，实读 {got?.Length ?? -1}）");
            }
        }
        finally { LibMpqNative.libmpq__archive_close(h); }
    }

    /// <summary>交叉验证：客户端游戏用的是 StormLib 读取，必须保证 StormLib 能正常打开并读到注入条目。</summary>
    private static void CrossCheckStormLib(string archivePath, List<(string ArcName, string DiskFile)> items, CancellationToken token)
    {
        StormLib.EnsureLoaded();
        if (!StormLib.SFileOpenArchive(archivePath, 0, StormLib.MPQ_OPEN_READ_ONLY, out var h) || h == IntPtr.Zero)
            throw new InvalidOperationException($"StormLib 交叉验证：无法打开归档 {Path.GetFileName(archivePath)}");
        try
        {
            int step = Math.Max(1, items.Count / 25);
            for (int i = 0; i < items.Count; i += step)
            {
                token.ThrowIfCancellationRequested();
                var name = items[i].ArcName;
                if (!StormLib.SFileOpenFileEx(h, name, StormLib.SFILE_OPEN_FROM_MPQ, out var fh) || fh == IntPtr.Zero)
                    throw new InvalidOperationException($"StormLib 交叉验证：打不开条目 {name}");
                var size = StormLib.SFileGetFileSize(fh, out var hi);
                StormLib.SFileCloseFile(fh);
                var diskLen = new FileInfo(items[i].DiskFile).Length;
                if ((((ulong)hi << 32) | size) != (ulong)diskLen)
                    throw new InvalidOperationException($"StormLib 交叉验证：{name} 大小不符（{size} ≠ {diskLen}）");
            }
        }
        finally { StormLib.SFileCloseArchive(h); }
    }

    /// <summary>
    /// 自动修复（对齐 ArchiveMaintenance.Repair + Rebuild）：备份原档 → 把可读且有名字的条目全部解出 →
    /// 用 writer_begin/write/finish 流式重建成干净的 MPQ v1 新档（3.3.5 兼容，扇区 4096，zlib，带 listfile）→
    /// 复核后原子替换。读不出的条目保留在报告中。
    /// </summary>
    public static int Repair(string archivePath, Action<string> log = null)
    {
        LibMpqNative.EnsureLoaded();
        var backup = archivePath + ".repairbak";
        File.Copy(archivePath, backup, true);
        var work = Path.Combine(Path.GetTempPath(), "libmpq_repair_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(work);
        try
        {
            var good = new List<(string Name, string Temp, ulong Size)>();
            var failed = new List<string>();
            var snap = ReadSnapshot(archivePath);
            log?.Invoke($"修复 {Path.GetFileName(archivePath)}：原档有效块 {snap.LiveBlocks.Count} 个，正在解出可读内容…");

            LibMpqNative.ThrowIfFailed(LibMpqNative.libmpq__archive_open(out var h, archivePath, -1), "修复时打开原档");
            try
            {
                foreach (var (idx, name, known) in snap.LiveBlocks)
                {
                    if (!known || IsReserved(name)) continue;
                    if (LibMpqNative.libmpq__file_size_unpacked(h, idx, out long size) != 0) { failed.Add(name); continue; }
                    var temp = Path.Combine(work, $"f_{idx:D6}.bin");
                    // 流式读出到磁盘（大条目不占内存）
                    if (LibMpqNative.libmpq__stream_open(h, idx, out var st) != 0) { failed.Add(name); continue; }
                    try
                    {
                        using var fs = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None);
                        byte[] buf = new byte[1 << 20];
                        IntPtr native = Marshal.AllocHGlobal(buf.Length);
                        try
                        {
                            long remain = size;
                            bool ok = true;
                            while (remain > 0)
                            {
                                long want = Math.Min(buf.Length, remain);
                                if (LibMpqNative.libmpq__stream_read(st, native, want, out long got) != 0 || got <= 0) { ok = false; break; }
                                Marshal.Copy(native, buf, 0, (int)got);
                                fs.Write(buf, 0, (int)got);
                                remain -= got;
                            }
                            if (!ok || remain != 0) { failed.Add(name); try { File.Delete(temp); } catch { } continue; }
                        }
                        finally { Marshal.FreeHGlobal(native); }
                    }
                    finally { LibMpqNative.libmpq__stream_close(st); }
                    good.Add((name, temp, (ulong)size));
                }
            }
            finally { LibMpqNative.libmpq__archive_close(h); }

            var tmp = archivePath + ".rebuild.tmp";
            if (File.Exists(tmp)) File.Delete(tmp);
            var create = new MpqArchiveCreateOptions
            {
                Version = 0, // MPQ v1：3.3.5 客户端 100% 兼容
                MaxFiles = (uint)(good.Count + 64),
                SectorSize = 4096,
                Flags = LibMpqNative.CreateListfile | LibMpqNative.CreateCompressionExtended,
                Attributes = 0,
            };
            IntPtr dst = IntPtr.Zero;
            var opt = LibMpqNative.BuildFileOptions(MpqCompression.Zlib);
            try
            {
                LibMpqNative.ThrowIfFailed(LibMpqNative.libmpq__archive_create(out dst, tmp, ref create), "创建重建归档");
                foreach (var (name, temp, size) in good)
                {
                    LibMpqNative.ThrowIfFailed(LibMpqNative.libmpq__writer_begin(dst, name, (long)size, ref opt, out IntPtr writer), "开始写入 " + name);
                    var bytes = File.ReadAllBytes(temp);
                    IntPtr buf = Marshal.AllocHGlobal(Math.Max(1, bytes.Length));
                    try
                    {
                        if (bytes.Length > 0)
                        {
                            Marshal.Copy(bytes, 0, buf, bytes.Length);
                            LibMpqNative.ThrowIfFailed(LibMpqNative.libmpq__writer_write(writer, buf, bytes.Length), "写入 " + name);
                        }
                        LibMpqNative.ThrowIfFailed(LibMpqNative.libmpq__writer_finish(writer), "完成写入 " + name);
                    }
                    finally { Marshal.FreeHGlobal(buf); }
                }
                LibMpqNative.ThrowIfFailed(LibMpqNative.libmpq__archive_close(dst), "收尾重建归档");
                dst = IntPtr.Zero;
            }
            catch
            {
                if (dst != IntPtr.Zero) { try { LibMpqNative.libmpq__archive_close(dst); } catch { } }
                try { File.Delete(tmp); } catch { }
                throw;
            }

            // 复核新档能打开且条目数 >= 写入数
            LibMpqNative.ThrowIfFailed(LibMpqNative.libmpq__archive_open(out var chk, tmp, -1), "复核新档打开");
            LibMpqNative.libmpq__archive_files(chk, out uint liveCount);
            LibMpqNative.libmpq__archive_close(chk);
            if (liveCount < good.Count) throw new InvalidOperationException($"重建归档复核失败：条目数 {liveCount} < 写入 {good.Count}");

            MoveWithRetry(tmp, archivePath);
            log?.Invoke($"修复完成：{Path.GetFileName(archivePath)} 重写 {good.Count} 个条目（跳过不可读 {failed.Count} 个）");
            return good.Count;
        }
        finally
        {
            try { Directory.Delete(work, true); } catch { }
        }
    }

    private static bool IsReserved(string name) =>
        name.Equals("(listfile)", StringComparison.OrdinalIgnoreCase)
        || name.Equals("(attributes)", StringComparison.OrdinalIgnoreCase)
        || name.Equals("(signature)", StringComparison.OrdinalIgnoreCase)
        || name.Equals("(user data)", StringComparison.OrdinalIgnoreCase);
}
