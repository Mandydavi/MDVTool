using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;

namespace MDVTool;

/// <summary>统一模型库条目（扫描结果）</summary>
public sealed class ModelItem
{
    public string Name { get; init; } = "";
    public string Path { get; init; } = "";
    public long Size { get; init; }
    public string Framework { get; init; } = "";
    public string FwKey { get; init; } = "";
    public string TypeKey { get; init; } = "";
    public string TypeLabel { get; init; } = "";
    public string Quant { get; init; } = "";
    public string SizeText { get; init; } = "";
    public string Dir { get; init; } = "";
    /// <summary>归档异常：框架/类型无法识别，或所在目录不在已知模型目录下</summary>
    public bool Anomaly { get; init; }
}

/// <summary>
/// 界面层共享的数据与操作：任务队列、下载执行、暂停/恢复/删除、模型扫描、引擎状态。
/// FluentWindow 与各页面都通过 AppHost.I 访问，避免页面之间互相耦合。
/// </summary>
public sealed class AppHost
{
    public static AppHost I { get; } = new();

    public ObservableCollection<DownloadTask> Tasks { get; } = new();
    public List<ModelItem> Models { get; private set; } = new();
    public ModelScanResult? LastScan { get; private set; }

    public event Action? TasksChanged;
    public event Action? ModelsChanged;
    public event Action<string>? ToastRequested;
    /// <summary>某个任务成功完成（界面层用来弹系统通知）</summary>
    public event Action<DownloadTask>? TaskCompleted;
    /// <summary>由主窗口每秒触发，用于刷新速度/时间等实时数据</summary>
    public event Action? Tick;

    /// <summary>自动化规则（rules.json），页面修改后调用 SaveRules 持久化</summary>
    public List<AutoRule> Rules { get; private set; } = RuleStore.Load();

    public void ReloadRules() => Rules = RuleStore.Load();
    public void SaveRules() { try { RuleStore.Save(Rules); } catch { } }

    private readonly Dictionary<string, CancellationTokenSource> _cts = new();
    private readonly HashSet<string> _paused = new();
    private readonly List<DownloadTask> _queue = new();
    private readonly Dictionary<string, int> _taskConns = new();
    private readonly SemaphoreSlim _engineGate = new(1, 1);
    private int _running;
    private bool _loaded;
    private bool _windowOpen = true;
    private bool _afterDoneFired;

    public AppSettings Settings => App.Settings;

    public void Toast(string msg) => ToastRequested?.Invoke(msg);
    public void Log(string s) => Debug.WriteLine("[MDV] " + s);

    /// <summary>每秒由主窗口调用：刷新界面数据，同时驱动计划任务（时间窗口 / 定时开始）</summary>
    public void RaiseTick()
    {
        Tick?.Invoke();
        SchedulerTick();
    }

    private void SchedulerTick()
    {
        var now = DateTime.Now;
        bool open = Scheduler.InWindow(Settings, now);
        if (open != _windowOpen)
        {
            _windowOpen = open;
            if (open)
            {
                Toast("已进入下载时间窗口，继续排队任务");
                PumpQueue();
            }
            else
            {
                Toast("已离开下载时间窗口，队列暂停启动新任务");
                TasksChanged?.Invoke();
            }
        }

        // 有到点的定时任务且队列还有空位时拉起
        if (open && _queue.Count > 0 && _running < Math.Max(1, Settings.MaxConcurrent) &&
            _queue.Any(t => Tasks.Contains(t) && Scheduler.IsDue(t, now)))
            PumpQueue();
    }

    // ==================================================================
    // 启动加载
    // ==================================================================
    public void EnsureLoaded()
    {
        if (_loaded) return;
        _loaded = true;
        _windowOpen = Scheduler.InWindow(Settings, DateTime.Now);
        LoadModelsCache();
        LoadTasks();
    }

    private void LoadTasks()
    {
        var interrupted = new List<DownloadTask>();
        try
        {
            foreach (var r in TaskStore.Load())
            {
                var t = new DownloadTask
                {
                    Url = r.Url, Host = r.Host, FileName = r.FileName, Folder = r.Folder,
                    DestPath = r.DestPath, SizeHint = r.SizeHint,
                    Priority = r.Priority, ScheduledAt = r.ScheduledAt,
                    ExpectedHash = r.ExpectedHash ?? "", HashAlgo = r.HashAlgo ?? "",
                    ActualHash = r.ActualHash ?? "", VerifyMessage = r.VerifyMessage ?? "",
                    RuleSummary = r.RuleSummary ?? "", LastConnections = r.LastConnections
                };
                if (r.AddedAt != default) t.AddedAt = r.AddedAt;
                if (Enum.TryParse<VerifyState>(r.VerifyState, out var vs)) t.VerifyState = vs;
                t.Total = r.Total;
                t.Done = r.Done;
                bool finished = Enum.TryParse<TaskStatus>(r.Status, out var st) &&
                                st is TaskStatus.Completed or TaskStatus.Failed or TaskStatus.Canceled;
                t.Status = finished ? st : TaskStatus.Canceled;
                t.Message = finished ? r.Message : "上次退出时未完成，可继续下载";
                Tasks.Add(t);

                // 上次退出时还没下完的直链任务：开启自动恢复时重新入队（续传）
                if (!finished && Settings.AutoResumeOnStart && !string.IsNullOrWhiteSpace(t.Url) &&
                    !t.Url.StartsWith("magnet:", StringComparison.OrdinalIgnoreCase))
                    interrupted.Add(t);
            }
        }
        catch { /* 历史损坏就当空 */ }

        if (interrupted.Count > 0)
        {
            foreach (var t in interrupted)
            {
                t.Status = TaskStatus.Queued;
                t.Message = "启动后自动继续";
                if (!_queue.Contains(t)) _queue.Add(t);
            }
            _windowOpen = Scheduler.InWindow(Settings, DateTime.Now);
            _ = Task.Run(async () =>
            {
                try { await Task.Delay(1500); } catch { }
                var disp = Application.Current?.Dispatcher;
                if (disp != null) _ = disp.BeginInvoke(new Action(PumpQueue));
                else PumpQueue();
            });
        }
    }

    public void Save() { try { TaskStore.Save(Tasks); } catch { } }

    // ==================================================================
    // 任务分类
    // ==================================================================
    public static bool IsActive(DownloadTask t) =>
        t.Status is TaskStatus.Racing or TaskStatus.Connecting or TaskStatus.Downloading or TaskStatus.Verifying;

    public List<DownloadTask> ActiveTasks() => Tasks.Where(IsActive).ToList();
    public List<DownloadTask> QueuedTasks() => Tasks.Where(t => t.Status == TaskStatus.Queued).ToList();
    public List<DownloadTask> DoneTasks() => Tasks.Where(t => t.Status == TaskStatus.Completed).OrderByDescending(t => t.AddedAt).ToList();
    public List<DownloadTask> FailedTasks() => Tasks.Where(t => t.Status is TaskStatus.Failed or TaskStatus.Canceled).OrderByDescending(t => t.AddedAt).ToList();

    public int ActiveCount => Tasks.Count(IsActive);
    public int QueuedCount => Tasks.Count(t => t.Status == TaskStatus.Queued);
    public int DoneCount => Tasks.Count(t => t.Status == TaskStatus.Completed);
    public double TotalSpeedBps => Tasks.Where(IsActive).Sum(t => t.SpeedBps);

    // ==================================================================
    // 创建任务 / 入队 / 执行
    // ==================================================================
    public DownloadTask CreateTask(string url, string? dirOverride = null, int priority = 1, DateTime? scheduledAt = null)
    {
        bool magnet = url.StartsWith("magnet:", StringComparison.OrdinalIgnoreCase);
        string fileName = "", host = "";

        if (magnet)
        {
            var m = Regex.Match(url, @"[?&]dn=([^&]+)");
            fileName = m.Success ? Uri.UnescapeDataString(m.Groups[1].Value) : "磁力任务";
            host = "BitTorrent";
        }
        else
        {
            try
            {
                var info = ComfyNet.Parse(url);
                fileName = info.FileName;
                host = info.Host;
            }
            catch { }
            if (string.IsNullOrWhiteSpace(fileName))
            {
                try { fileName = Path.GetFileName(new Uri(url).AbsolutePath); } catch { }
                try { host = new Uri(url).Host; } catch { }
            }
            if (!string.IsNullOrWhiteSpace(fileName)) fileName = Uri.UnescapeDataString(fileName);
            if (string.IsNullOrWhiteSpace(fileName)) fileName = "download.bin";
        }

        foreach (var ch in Path.GetInvalidFileNameChars()) fileName = fileName.Replace(ch, '_');

        string dir = !string.IsNullOrWhiteSpace(dirOverride)
            ? dirOverride!
            : (IsModelFile(fileName) ? Settings.ModelsDir : Settings.DownloadDir);
        try { Directory.CreateDirectory(dir); } catch { }
        string dest = UniquePath(Path.Combine(dir, fileName));

        return new DownloadTask
        {
            Url = url,
            Host = host,
            FileName = Path.GetFileName(dest),
            Folder = dir,
            DestPath = dest,
            Priority = Math.Clamp(priority, 0, 2),
            ScheduledAt = scheduledAt
        };
    }

    public void StartTask(DownloadTask task, int conns = 0)
    {
        if (conns > 0) _taskConns[task.Id] = conns;
        task.Status = TaskStatus.Queued;
        task.Message = task.ScheduledAt != null && task.ScheduledAt > DateTime.Now
            ? "定时 " + task.ScheduledAt.Value.ToString("M/d HH:mm") + " 开始"
            : "";
        _afterDoneFired = false;
        Tasks.Insert(0, task);
        Save();
        if (!_queue.Contains(task)) _queue.Add(task);
        TasksChanged?.Invoke();
        PumpQueue();
    }

    /// <summary>
    /// 队列调度：遵守并发上限、下载时间窗口、任务优先级与定时开始时间。
    /// 窗口外 / 未到点的任务留在队列里等待，不会丢。
    /// </summary>
    public void PumpQueue()
    {
        int max = Math.Max(1, Settings.MaxConcurrent);
        var now = DateTime.Now;
        _windowOpen = Scheduler.InWindow(Settings, now);

        if (_windowOpen)
        {
            // 优先级高的先跑；同优先级按定时时间、再按入队先后（OrderBy 稳定排序）
            var ordered = _queue.Where(Tasks.Contains)
                .OrderByDescending(t => t.Priority)
                .ThenBy(t => t.ScheduledAt ?? DateTime.MinValue)
                .ToList();

            foreach (var t in ordered)
            {
                if (_running >= max) break;
                if (!Scheduler.IsDue(t, now)) continue;
                _queue.Remove(t);
                _running++;
                _ = RunTaskAsync(t);
            }
        }
        TasksChanged?.Invoke();
    }

    /// <summary>
    /// 按文件大小给一个初始连接数上限（之后再由实测选最快档位）：
    /// &lt;50MB → 2；&lt;500MB → 4；&lt;2GB → 8；更大 → 16（aria2 单服务器上限就是 16）。
    /// </summary>
    private static int InitialConnections(long total, int max)
    {
        int n;
        if (total <= 0) n = 8;
        else if (total < 50L * 1024 * 1024) n = 2;
        else if (total < 500L * 1024 * 1024) n = 4;
        else if (total < 2L * 1024 * 1024 * 1024) n = 8;
        else n = 16;
        return Math.Min(max, n);
    }

    private bool EnsureDiskSpace(DownloadTask task, long need)
    {
        if (!Settings.CheckDiskSpace || need <= 0) return true;
        try
        {
            var dir = Path.GetDirectoryName(task.DestPath);
            if (string.IsNullOrEmpty(dir)) return true;
            var root = Path.GetPathRoot(Path.GetFullPath(dir));
            if (string.IsNullOrEmpty(root)) return true;

            var drive = new DriveInfo(root);
            long free = drive.AvailableFreeSpace;
            const long reserve = 512L * 1024 * 1024;
            if (free >= need + reserve) return true;

            var msg = $"{task.FileName}\n\n需要 {Fmt.Human(need)}，{root} 只剩 {Fmt.Human(free)}。\n\n仍然开始下载吗？";
            var disp = Application.Current?.Dispatcher;
            if (disp != null && !disp.CheckAccess())
                return disp.Invoke(() => MessageBox.Show(msg, "磁盘空间不足", MessageBoxButton.YesNo, MessageBoxImage.Warning) == MessageBoxResult.Yes);
            return MessageBox.Show(msg, "磁盘空间不足", MessageBoxButton.YesNo, MessageBoxImage.Warning) == MessageBoxResult.Yes;
        }
        catch { return true; }
    }

    private async Task RunTaskAsync(DownloadTask task)
    {
        var cts = new CancellationTokenSource();
        _cts[task.Id] = cts;
        var ct = cts.Token;

        try
        {
            await EnsureEngineAsync();
            task.Status = TaskStatus.Connecting;

            var url = task.Url;

            // ---------------- BT / 磁力 ----------------
            if (url.StartsWith("magnet:", StringComparison.OrdinalIgnoreCase) ||
                url.EndsWith(".torrent", StringComparison.OrdinalIgnoreCase))
            {
                try { Directory.CreateDirectory(Path.GetDirectoryName(task.DestPath)!); } catch { }
                var okBt = await Aria2.DownloadTorrentAsync(task, url, Path.GetDirectoryName(task.DestPath)!, Log, ct);
                if (okBt)
                {
                    task.Status = TaskStatus.Completed;
                    if (task.Total > 0) task.Done = task.Total;
                }
                else
                {
                    task.Status = TaskStatus.Failed;
                    task.Message = "种子下载失败";
                }
                return;
            }

            // ---------------- HTTP(S) / FTP 直链 ----------------
            var info = ComfyNet.Parse(url);

            // 1) 非多源且开启竞速：先挑一个最快的源
            if (Settings.RaceSources && !Settings.TurboMultiSource)
            {
                task.Status = TaskStatus.Racing;
                var (best, _) = await ComfyNet.RaceAsync(url, info, Log, ct);
                if (!string.IsNullOrWhiteSpace(best)) url = best;
            }

            // 2) HEAD：总大小 + 服务器是否支持 Range（不支持就只能单连接）
            long total = task.SizeHint;
            bool ranges = true;
            try
            {
                var (t, _, r) = await ComfyNet.HeadAsync(url, ct);
                if (t > 0) { total = t; task.Total = t; task.SizeHint = t; }
                ranges = r;
            }
            catch { /* 探测失败按未知大小处理 */ }
            if (total > 0) task.Total = total;

            // 3) 磁盘空间预检
            if (!EnsureDiskSpace(task, total))
            {
                task.Status = TaskStatus.Canceled;
                task.Message = "磁盘空间不足，已跳过";
                return;
            }

            try { Directory.CreateDirectory(Path.GetDirectoryName(task.DestPath)!); } catch { }

            // 4) 连接数策略
            //    - 弹窗里手动指定的线程数：直接用
            //    - 不支持 Range：单连接
            //    - 自动：按文件大小给上界 → 多源并发（TurboSources 探测所有镜像 + 校验一致性）或
            //      PickConnectionsAsync 实测 1/4/16 档选最快
            int conns = 16;
            bool autoTuned = false;
            TurboPlan? plan = null;

            if (_taskConns.TryGetValue(task.Id, out var custom) && custom > 0)
            {
                conns = custom;
                autoTuned = true;
            }
            else if (!ranges)
            {
                conns = 1;
                autoTuned = true;
            }
            else if (Settings.AutoConnections)
            {
                int cap = InitialConnections(total, TurboSources.MaxConnections);

                if (Settings.TurboMultiSource)
                {
                    task.Status = TaskStatus.Racing;
                    try { plan = await TurboSources.BuildAsync(url, info, true, cap, Log, ct); }
                    catch { plan = null; }
                    if (plan != null && plan.Urls.Count > 0) url = plan.Urls[0];
                    if (plan == null) { conns = cap; autoTuned = true; }
                }

                if (plan == null)
                {
                    conns = await ComfyNet.PickConnectionsAsync(url, total, cap, Log, ct);
                    autoTuned = true;
                }
            }
            else
            {
                conns = Settings.Connections;
            }

            int finalConns = plan?.Connections ?? conns;
            int perServer = plan?.PerServer ?? 0;
            task.LastConnections = finalConns;

            // 5) 下载（多源 / 测速 / 慢速补线程全部交给 aria2 与调度层）
            var ok = await Aria2.DownloadAsync(
                task, url, total, finalConns, Log, ct,
                autoTuned: autoTuned,
                extraUrls: plan?.Urls,
                perServer: perServer,
                adaptiveBoost: Settings.AdaptiveBoost);

            if (!ok)
            {
                task.Status = TaskStatus.Failed;
                task.Message = "下载未完成（再次开始会续传）";
                return;
            }

            // 6) 完整性校验：SHA-256 / SHA-1 / MD5；无依据时只对 safetensors 做结构检查
            task.Status = TaskStatus.Verifying;
            task.Message = "正在校验完整性…";
            try
            {
                var vr = await Checksum.VerifyTaskAsync(task, p =>
                {
                    if (p > 0 && p < 100) task.Message = $"正在校验完整性… {p:0}%";
                }, ct);
                task.Message = vr.Message;
                if (vr.State == VerifyState.Mismatch)
                {
                    task.Status = TaskStatus.Failed;
                    task.Message = "校验失败：" + vr.Message;
                    return;
                }
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                task.Message = "校验异常：" + ex.Message;
            }

            // 7) 自动化规则：校验 / 解压 / 移动 / 通知 / 刷新模型库
            try
            {
                var summary = await RuleEngine.RunAsync(task, Rules, Log, ct);
                if (!string.IsNullOrWhiteSpace(summary)) task.Message = summary.Replace("\n", "；");
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) { Log("自动化规则执行失败：" + ex.Message); }

            // 8) 非模型文件按类型自动归档（设置页「自动分类」开关）
            if (Settings.AutoCategory && !IsModelFile(task.FileName) && File.Exists(task.DestPath))
            {
                try
                {
                    var targetDir = CategoryRouter.Route(Settings.DownloadDir, task.FileName, null, false, true);
                    var curDir = Path.GetDirectoryName(task.DestPath) ?? "";
                    if (!string.Equals(Path.GetFullPath(curDir).TrimEnd('\\'),
                            Path.GetFullPath(targetDir).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
                    {
                        Directory.CreateDirectory(targetDir);
                        var dest = UniquePath(Path.Combine(targetDir, Path.GetFileName(task.DestPath)));
                        File.Move(task.DestPath, dest);
                        task.DestPath = dest;
                        task.FileName = Path.GetFileName(dest);
                        task.Folder = targetDir;
                        task.RefreshAll();
                    }
                }
                catch (Exception ex) { Log("自动分类失败：" + ex.Message); }
            }

            task.Status = TaskStatus.Completed;
            if (task.Total > 0) task.Done = task.Total;

            var doneDisp = Application.Current?.Dispatcher;
            if (doneDisp != null) _ = doneDisp.BeginInvoke(new Action(() => TaskCompleted?.Invoke(task)));
            else TaskCompleted?.Invoke(task);
        }
        catch (OperationCanceledException)
        {
            task.Status = TaskStatus.Canceled;
            task.Message = _paused.Contains(task.Id) ? "已暂停" : "已取消";
        }
        catch (Exception ex)
        {
            task.Status = TaskStatus.Failed;
            task.Message = ex.Message;
        }
        finally
        {
            task.SpeedBps = 0;
            _cts.Remove(task.Id);
            _paused.Remove(task.Id);
            _taskConns.Remove(task.Id);
            Save();
            _running--;
            var disp = Application.Current?.Dispatcher;
            if (disp != null)
            {
                _ = disp.BeginInvoke(new Action(() =>
                {
                    TasksChanged?.Invoke();
                    PumpQueue();
                    CheckAfterAllDone();
                }));
            }
        }
    }

    /// <summary>队列清空后执行「全部完成后动作」（关机 / 睡眠）；有失败任务时取消执行</summary>
    private void CheckAfterAllDone()
    {
        if (_afterDoneFired) return;
        var act = (Settings.AfterAllDone ?? "none").ToLowerInvariant();
        if (act == "none") return;
        if (_running > 0 || _queue.Count > 0) return;
        if (Tasks.Any(t => t.Status is TaskStatus.Queued or TaskStatus.Downloading
                or TaskStatus.Connecting or TaskStatus.Racing or TaskStatus.Verifying)) return;
        if (!Tasks.Any(t => t.Status == TaskStatus.Completed)) return;

        if (Tasks.Any(t => t.Status == TaskStatus.Failed))
        {
            _afterDoneFired = true;
            Toast("有任务失败或校验不通过，已取消「完成后" + (act == "shutdown" ? "关机" : "睡眠") + "」");
            return;
        }

        _afterDoneFired = true;
        var msg = Scheduler.RunAfterAllDone(Settings);
        if (!string.IsNullOrWhiteSpace(msg)) Toast(msg);
    }

    /// <summary>手动触发：全部完成后的动作（计划任务页的「立即测试」用不到，仅保留给将来）</summary>
    public bool IsWindowOpenNow => Scheduler.InWindow(Settings, DateTime.Now);

    // ==================================================================
    // 暂停 / 继续 / 删除
    // ==================================================================
    public void PauseTask(DownloadTask t)
    {
        if (t.Status is TaskStatus.Completed or TaskStatus.Canceled or TaskStatus.Failed) return;

        if (_cts.TryGetValue(t.Id, out var c))
        {
            _paused.Add(t.Id);
            try { c.Cancel(); } catch { }
        }
        else
        {
            _queue.Remove(t);
            t.Status = TaskStatus.Canceled;
            t.Message = "已暂停";
            Save();
            TasksChanged?.Invoke();
        }
    }

    public void ResumeTask(DownloadTask t)
    {
        if (t.Status is TaskStatus.Completed or TaskStatus.Queued ||
            t.Status is TaskStatus.Downloading or TaskStatus.Connecting or TaskStatus.Racing or TaskStatus.Verifying)
            return;
        t.Status = TaskStatus.Queued;
        t.Message = "";
        if (!_queue.Contains(t)) _queue.Add(t);
        TasksChanged?.Invoke();
        PumpQueue();
    }

    public void RemoveTask(DownloadTask t)
    {
        if (_cts.TryGetValue(t.Id, out var c)) { try { c.Cancel(); } catch { } }
        _queue.Remove(t);
        Tasks.Remove(t);
        Save();
        TasksChanged?.Invoke();
    }

    public void PauseAll()
    {
        foreach (var t in Tasks.ToList())
            if (t.Status is TaskStatus.Downloading or TaskStatus.Connecting or TaskStatus.Racing or TaskStatus.Verifying or TaskStatus.Queued)
                PauseTask(t);
    }

    /// <summary>继续全部：恢复所有已停止 / 失败且有下载来源的任务</summary>
    public void ResumeAll()
    {
        var list = Tasks.Where(t => t.Status is TaskStatus.Failed or TaskStatus.Canceled &&
                                    !string.IsNullOrWhiteSpace(t.Url)).ToList();
        foreach (var t in list) ResumeTask(t);
        if (list.Count > 0) Toast($"已继续 {list.Count} 个任务");
    }

    // ==================================================================
    // 优先级 / 定时开始 / 校验 / 诊断
    // ==================================================================
    public void SetPriority(DownloadTask t, int priority)
    {
        t.Priority = Math.Clamp(priority, 0, 2);
        Save();
        TasksChanged?.Invoke();
        PumpQueue();
    }

    public void SetScheduledAt(DownloadTask t, DateTime? at)
    {
        t.ScheduledAt = at;
        if (t.Status == TaskStatus.Queued)
            t.Message = at != null && at > DateTime.Now ? "定时 " + at.Value.ToString("M/d HH:mm") + " 开始" : "";
        Save();
        TasksChanged?.Invoke();
        PumpQueue();
    }

    /// <summary>手动校验一个任务的文件（任务详情里的「校验文件」按钮）</summary>
    public async Task<VerifyResult> VerifyTaskNowAsync(DownloadTask t, Action<double>? progress, CancellationToken ct)
    {
        var r = await Checksum.VerifyTaskAsync(t, progress, ct);
        Save();
        return r;
    }

    /// <summary>手动触发一次下载诊断并写回任务</summary>
    public async Task<DiagnosticReport> DiagnoseTaskAsync(DownloadTask t, CancellationToken ct)
    {
        var report = await DownloadDiagnostics.DiagnoseAsync(t, ct);
        t.Diagnostic = report;
        return report;
    }

    // ==================================================================
    // 引擎（aria2c）
    // ==================================================================
    public async Task EnsureEngineAsync()
    {
        if (Aria2.Find() != null) return;
        await _engineGate.WaitAsync();
        try
        {
            if (Aria2.Find() != null) return;
            await InstallEngineAsync();
        }
        finally { _engineGate.Release(); }
    }

    private async Task InstallEngineAsync()
    {
        const string url = "https://github.com/aria2/aria2/releases/download/release-1.37.0/aria2-1.37.0-win-64bit-build1.zip";
        var target = Path.Combine(AppContext.BaseDirectory, "aria2c.exe");
        var tmp = Path.Combine(Path.GetTempPath(), "aria2-" + Guid.NewGuid().ToString("N") + ".zip");
        try
        {
            using (var resp = await ComfyNet.Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead))
            {
                resp.EnsureSuccessStatusCode();
                await using var fs = File.Create(tmp);
                await resp.Content.CopyToAsync(fs);
            }
            using (var zip = ZipFile.OpenRead(tmp))
            {
                var entry = zip.Entries.FirstOrDefault(e => e.Name.Equals("aria2c.exe", StringComparison.OrdinalIgnoreCase));
                if (entry == null) throw new InvalidOperationException("压缩包里没有 aria2c.exe");
                var staging = target + ".new";
                entry.ExtractToFile(staging, overwrite: true);
                if (File.Exists(target)) File.Delete(target);
                File.Move(staging, target);
            }
            Aria2.ResetCache();
        }
        catch { /* 下次启动或开始下载时再试 */ }
        finally
        {
            try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
        }
    }

    public bool EngineReady => Aria2.Find() != null;

    // ==================================================================
    // 浏览器接管：BrowserBridge 只监听 127.0.0.1:18765
    // ==================================================================
    public void StartBrowserBridge()
    {
        if (!Settings.BrowserSniff || BrowserBridge.IsRunning) return;
        BrowserBridge.Start(url =>
        {
            var disp = Application.Current?.Dispatcher;
            if (disp != null) _ = disp.BeginInvoke(new Action(() => OnBrowserUrl(url)));
        }, Log);
    }

    public void StopBrowserBridge() => BrowserBridge.Stop();

    private void OnBrowserUrl(string url)
    {
        if (string.IsNullOrWhiteSpace(url)) return;
        var raw = url.Trim();
        var link = LinkGrabber.Classify(raw);
        bool direct = link.KindKey is "model" or "archive" or "video" or "audio" or "image" or "doc" or "program" or "magnet";
        if (direct)
        {
            try
            {
                var task = CreateTask(raw);
                StartTask(task);
                Toast("已接管浏览器下载：" + task.FileName);
                return;
            }
            catch (Exception ex)
            {
                Log("接管浏览器链接失败：" + ex.Message);
            }
        }
        if (Application.Current?.MainWindow is FluentWindow w) w.OpenAddDialog(raw);
        else Toast("收到浏览器链接：" + raw);
    }

    // ==================================================================
    // 模型库
    // ==================================================================
    private int _scanning;

    /// <summary>扫描模型目录（同一时刻只跑一次）；结果写到 data\models-cache.json，下次启动先读缓存再后台刷新</summary>
    public async Task ScanModelsAsync()
    {
        if (Interlocked.Exchange(ref _scanning, 1) == 1) return;
        try
        {
            var roots = ModelScanRoots();

            ModelScanResult res;
            try { res = await Task.Run(() => ModelScanner.Scan(roots, 5)); }
            catch { res = new ModelScanResult(); }

            LastScan = res;
            SaveModelsCache(res);
            var items = res.Hits.Select(ToModelItem).OrderByDescending(m => m.Size).ToList();

            var disp = Application.Current?.Dispatcher;
            if (disp != null && !disp.CheckAccess())
                disp.Invoke(() => { Models = items; ModelsChanged?.Invoke(); });
            else { Models = items; ModelsChanged?.Invoke(); }
        }
        finally { Interlocked.Exchange(ref _scanning, 0); }
    }

    /// <summary>模型库扫描目录：模型根目录 + 额外扫描目录（统一路径格式后去重，避免同一目录扫两遍）</summary>
    public List<string> ModelScanRoots()
    {
        var roots = new List<string>();
        void Add(string? d)
        {
            if (string.IsNullOrWhiteSpace(d)) return;
            var t = d.Trim();
            try { t = Path.GetFullPath(t).TrimEnd('\\'); } catch { }
            if (!roots.Any(x => string.Equals(x, t, StringComparison.OrdinalIgnoreCase))) roots.Add(t);
        }
        Add(Settings.ModelsDir);
        foreach (var d in Settings.ModelScanDirs ?? new()) Add(d);
        return roots;
    }

    private static string ModelsCachePath => Path.Combine(TaskStore.DataDir, "models-cache.json");

    private void SaveModelsCache(ModelScanResult res)
    {
        try
        {
            Directory.CreateDirectory(TaskStore.DataDir);
            File.WriteAllText(ModelsCachePath, JsonSerializer.Serialize(res.Hits));
        }
        catch { /* 缓存写不下不影响使用 */ }
    }

    /// <summary>启动时先用上次扫描结果把模型库填上，避免等磁盘扫描才出列表</summary>
    private void LoadModelsCache()
    {
        try
        {
            if (!File.Exists(ModelsCachePath)) return;
            var hits = JsonSerializer.Deserialize<List<ModelHit>>(File.ReadAllText(ModelsCachePath));
            if (hits == null || hits.Count == 0) return;
            Models = hits.Select(ToModelItem).OrderByDescending(m => m.Size).ToList();
            ModelsChanged?.Invoke();
        }
        catch { /* 缓存损坏就等后台扫描 */ }
    }

    private static ModelItem ToModelItem(ModelHit h)
    {
        var (tk, tl) = KindOf(h);
        return new ModelItem
        {
            Name = h.Name,
            Path = h.Path,
            Size = h.Size,
            Framework = h.Framework,
            FwKey = FwKeyOf(h.Framework),
            TypeKey = tk,
            TypeLabel = tl,
            Quant = QuantOf(h.Name),
            SizeText = Fmt.Human(h.Size),
            Dir = Path.GetDirectoryName(h.Path) ?? "",
            Anomaly = h.Framework == "其他" || tk == "other"
        };
    }

    private static string FwKeyOf(string fw) => fw switch
    {
        "ComfyUI" => "comfyui",
        "Ollama" => "ollama",
        "LM Studio" => "lmstudio",
        "SD WebUI" => "webui",
        "HF 缓存" => "hf",
        _ => "local"
    };

    private static (string Key, string Label) KindOf(ModelHit h)
    {
        string p = h.Path.Replace('/', '\\').ToLowerInvariant();
        string ext = Path.GetExtension(h.Path).ToLowerInvariant();

        if (ext is ".gguf" or ".ggml") return ("llm", "对话模型 / GGUF");
        if (p.Contains("\\loras\\")) return ("lora", "LoRA");
        if (p.Contains("\\vae\\")) return ("vae", "VAE");
        if (p.Contains("controlnet")) return ("control", "ControlNet");
        if (p.Contains("embedding")) return ("embed", "Embedding");
        if (p.Contains("clip_vision") || p.Contains("\\vision\\")) return ("vision", "视觉");
        if (p.Contains("whisper") || p.Contains("\\audio\\")) return ("audio", "语音");
        if (p.Contains("\\checkpoints\\") || p.Contains("\\diffusion_models\\") || p.Contains("\\stable-diffusion\\")) return ("ckpt", "Checkpoint");
        if (p.Contains("\\upscale") || p.Contains("esrgan")) return ("upscale", "Upscale");
        if (p.Contains("\\text_encoder")) return ("textenc", "Text Encoder");

        return h.Kind switch
        {
            "GGUF" => ("llm", "对话模型 / GGUF"),
            "Checkpoint" => ("ckpt", "Checkpoint"),
            "ONNX" => ("other", "ONNX"),
            _ => ("ckpt", "Checkpoint")
        };
    }

    private static string QuantOf(string name)
    {
        var m = Regex.Match(name, @"(?i)(q\d(?:_[a-z0-9]+)*|fp16|fp32|f16|f32|bf16|int4|int8)");
        return m.Success ? m.Groups[1].Value.ToUpperInvariant() : "—";
    }

    public static bool IsModelFile(string fileName)
    {
        string ext = Path.GetExtension(fileName).ToLowerInvariant();
        return ext is ".safetensors" or ".ckpt" or ".pt" or ".pth" or ".gguf" or ".ggml" or ".onnx" or ".bin" or ".sft";
    }

    public static string UniquePath(string path)
    {
        if (!File.Exists(path)) return path;
        string dir = Path.GetDirectoryName(path)!;
        string name = Path.GetFileNameWithoutExtension(path);
        string ext = Path.GetExtension(path);
        for (int i = 1; i < 1000; i++)
        {
            var p = Path.Combine(dir, $"{name} ({i}){ext}");
            if (!File.Exists(p)) return p;
        }
        return path;
    }
}
