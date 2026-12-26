using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Threading;
using System.Threading.Tasks;

namespace MDVTool;

/// <summary>下载诊断报告</summary>
public sealed class DiagnosticReport
{
    public string Url { get; set; } = "";
    public string At { get; set; } = "";
    /// <summary>瓶颈分类：ok / no-range / slow-server / rate-limited / blocked / server-error / too-many-conns / p2p / error</summary>
    public string Bottleneck { get; set; } = "ok";
    public string BottleneckTitle { get; set; } = "";
    public string CurrentSpeed { get; set; } = "";
    public string ServerStatus { get; set; } = "";
    public string RangeText { get; set; } = "";
    public string ServerText { get; set; } = "";
    public string SizeText { get; set; } = "";
    public string ConnectionsText { get; set; } = "";
    public string Summary { get; set; } = "";
    public string Advice { get; set; } = "";
    public List<string> Details { get; set; } = new();

    public string ToText()
    {
        var sb = new System.Text.StringBuilder();
        sb.AppendLine($"下载诊断报告 · {At}");
        sb.AppendLine($"地址：{Url}");
        sb.AppendLine($"瓶颈：{BottleneckTitle}");
        sb.AppendLine($"当前速度：{CurrentSpeed}");
        sb.AppendLine($"连接状态：{ServerStatus}");
        sb.AppendLine($"Range 支持：{RangeText}");
        sb.AppendLine($"服务器：{ServerText}");
        sb.AppendLine($"文件大小：{SizeText}");
        sb.AppendLine($"连接数：{ConnectionsText}");
        sb.AppendLine($"结论：{Summary}");
        if (!string.IsNullOrWhiteSpace(Advice)) sb.AppendLine($"建议：{Advice}");
        if (Details.Count > 0)
        {
            sb.AppendLine("详情：");
            foreach (var d in Details) sb.AppendLine("  · " + d);
        }
        return sb.ToString();
    }
}

/// <summary>
/// 下载诊断：探测源站的响应码、Range 分段能力、服务器与实测吞吐，
/// 结合任务当前的连接数与速度，给出「为什么慢」的结论与建议。
/// </summary>
public static class DownloadDiagnostics
{
    private const int SampleBytes = 256 * 1024;

    public static async Task<DiagnosticReport> DiagnoseAsync(DownloadTask task, CancellationToken ct)
    {
        var r = new DiagnosticReport
        {
            Url = task.Url,
            At = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
            CurrentSpeed = task.SpeedBps > 1 ? Fmt.Speed(task.SpeedBps) : "—",
            ConnectionsText = task.LastConnections > 0 ? $"{task.LastConnections} 连接" : "未知"
        };

        if (string.IsNullOrWhiteSpace(task.Url))
        {
            r.Bottleneck = "error";
            r.BottleneckTitle = "没有下载来源";
            r.ServerStatus = "—";
            r.RangeText = "不适用";
            r.ServerText = "—";
            r.SizeText = task.Total > 0 ? Fmt.Human(task.Total) : "未知";
            r.Summary = "这是一个本地补录的任务，没有可探测的下载地址，无法做网络诊断。";
            r.Advice = "对正在下载或下载过的远程任务使用诊断，才能看到源站响应与瓶颈结论。";
            return r;
        }

        if (task.Url.StartsWith("magnet:", StringComparison.OrdinalIgnoreCase) ||
            task.Url.EndsWith(".torrent", StringComparison.OrdinalIgnoreCase))
        {
            r.Bottleneck = "p2p";
            r.BottleneckTitle = "P2P 任务";
            r.ServerStatus = "正常";
            r.RangeText = "不适用";
            r.ServerText = "BitTorrent";
            r.SizeText = task.Total > 0 ? Fmt.Human(task.Total) : "未知";
            r.Summary = "磁力 / BT 任务速度取决于做种节点数量与连通性，不走 HTTP 分段下载。";
            r.Advice = "检查网络是否封锁 BT 端口，换一个 tracker 或稍后重试；冷门种子速度低属于正常现象。";
            return r;
        }

        int status = 0;
        string server = "";
        bool rangeSupported = false;
        long contentLength = 0;

        // 1) 先发一个 Range: 0-0 的请求，拿到状态码、Server、Accept-Ranges 与总长度
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, task.Url);
            req.Headers.Range = new RangeHeaderValue(0, 0);
            using var resp = await ComfyNet.Http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
            status = (int)resp.StatusCode;
            server = resp.Headers.Server?.ToString() ?? "";
            contentLength = resp.Content.Headers.ContentRange?.Length ?? resp.Content.Headers.ContentLength ?? 0;
            rangeSupported = resp.StatusCode == HttpStatusCode.PartialContent ||
                             resp.Headers.AcceptRanges.Contains("bytes");
            r.Details.Add($"探测请求：GET Range 0-0 → HTTP {status}");
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            r.Details.Add("探测请求失败：" + ex.Message);
        }

        // 2) 小样本测速：读 256 KB 计时
        double sampleBps = 0;
        long got = 0;
        var sw = Stopwatch.StartNew();
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, task.Url);
            req.Headers.Range = new RangeHeaderValue(0, SampleBytes - 1);
            using var resp = await ComfyNet.Http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
            if (status == 0) status = (int)resp.StatusCode;
            if (resp.StatusCode == HttpStatusCode.PartialContent) rangeSupported = true;
            await using var stream = await resp.Content.ReadAsStreamAsync(ct);
            var buf = new byte[32 * 1024];
            int n;
            while (got < SampleBytes && (n = await stream.ReadAsync(buf.AsMemory(0, buf.Length), ct)) > 0)
                got += n;
            sw.Stop();
            if (sw.Elapsed.TotalSeconds > 0.001 && got > 0) sampleBps = got / sw.Elapsed.TotalSeconds;
            r.Details.Add($"样本读取：{Fmt.Human(got)} / {sw.Elapsed.TotalSeconds:0.00} s = {Fmt.Speed(sampleBps)}");
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            r.Details.Add("样本读取失败：" + ex.Message);
        }

        r.ServerStatus = status == 0 ? "无法连接" : status is >= 200 and < 300 ? "正常" : $"异常（HTTP {status}）";
        r.RangeText = rangeSupported ? "支持（可分段 / 断点续传）" : "不支持（仅单连接）";
        r.ServerText = string.IsNullOrWhiteSpace(server) ? "未提供" : server;
        r.SizeText = contentLength > 0 ? Fmt.Human(contentLength) : (task.Total > 0 ? Fmt.Human(task.Total) : "未知");

        // 3) 分类结论
        if (status == 0)
        {
            r.Bottleneck = "error";
            r.BottleneckTitle = "无法连接下载源";
            r.Summary = "探测请求没有拿到任何 HTTP 响应，可能是网络不通、代理未生效或域名解析失败。";
            r.Advice = "检查网络与代理设置，或换一个镜像源重试。";
        }
        else if (status is 403 or 401)
        {
            r.Bottleneck = "blocked";
            r.BottleneckTitle = "访问被拒绝";
            r.Summary = $"服务器返回 HTTP {status}，当前链接没有访问权限或需要登录 / 授权。";
            r.Advice = "确认链接是否已过期，或从官方页面重新获取下载地址；本工具不会绕过访问控制。";
        }
        else if (status == 429)
        {
            r.Bottleneck = "rate-limited";
            r.BottleneckTitle = "请求被限流";
            r.Summary = "服务器返回 HTTP 429，短时间内请求过多，增加连接数只会让情况更糟。";
            r.Advice = "降低并发连接数，稍等几分钟再继续下载。";
        }
        else if (status >= 500)
        {
            r.Bottleneck = "server-error";
            r.BottleneckTitle = "服务器异常";
            r.Summary = $"服务器返回 HTTP {status}，属于源站自身故障。";
            r.Advice = "稍后重试，或改用其他镜像源。";
        }
        else if (!rangeSupported)
        {
            r.Bottleneck = "no-range";
            r.BottleneckTitle = "服务器未提供分段下载";
            r.Summary = "服务器未返回 Accept-Ranges，增加连接数无法提升速度。";
            r.Advice = "建议测试其他可信镜像源，或使用单连接下载。";
        }
        else if (sampleBps > 0 && sampleBps < 512 * 1024)
        {
            r.Bottleneck = "slow-server";
            r.BottleneckTitle = "源站速度受限";
            r.Summary = $"源站单连接实测仅 {Fmt.Speed(sampleBps)}，即使多线程也受源站带宽限制。";
            r.Advice = "尝试其他镜像源（多源并发已开启时会自动叠加）；若源站对并发有惩罚，减少连接数反而更快。";
        }
        else if (task.LastConnections > 16 && task.SpeedBps > 0 && task.SpeedBps < 1024 * 1024)
        {
            r.Bottleneck = "too-many-conns";
            r.BottleneckTitle = "连接数可能过多";
            r.Summary = $"当前使用了 {task.LastConnections} 个连接但速度仍低于 1 MB/s，源站可能对并发连接有惩罚性限速。";
            r.Advice = "把连接数降到 4–8 试试；ModelScope 等站点单连接往往更快。";
        }
        else
        {
            r.Bottleneck = "ok";
            r.BottleneckTitle = "未发现明显瓶颈";
            r.Summary = $"源站响应正常，样本速度 {Fmt.Speed(sampleBps)}，支持分段下载。";
            r.Advice = task.SpeedBps > 0 && sampleBps > 0 && task.SpeedBps < sampleBps * 0.4
                ? "实际下载速度明显低于源站样本速度，瓶颈可能在本机网络、磁盘写入或并发任务过多。"
                : "当前配置合理，无需调整。";
        }

        return r;
    }
}
