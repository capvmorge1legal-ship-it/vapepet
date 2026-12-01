using System;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

partial class VapePet
{
    static readonly HttpClient probeClient = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false })
    {
        Timeout = Timeout.InfiniteTimeSpan
    };
    static readonly object probeLogLock = new();
    readonly record struct ProbeResult(HttpStatusCode? Status, string Body, int Milliseconds);

    async Task<ProbeResult> ProbeHttp(string url, int timeout, bool readBody, Action<string> validate = null)
    {
        var watch = Stopwatch.StartNew();
        HttpStatusCode? status = null;
        string error = null;
        bool vpn = vpnName != null;
        try
        {
            using var cancellation = new CancellationTokenSource(timeout);
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36");
            using var response = await probeClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellation.Token).ConfigureAwait(false);
            status = response.StatusCode;
            if (!readBody) return new ProbeResult(status, null, (int)watch.ElapsedMilliseconds);
            response.EnsureSuccessStatusCode();
            string body = await response.Content.ReadAsStringAsync(cancellation.Token).ConfigureAwait(false);
            validate?.Invoke(body);
            return new ProbeResult(status, body, (int)watch.ElapsedMilliseconds);
        }
        catch (OperationCanceledException ex) { error = $"timeout {timeout} ms: {ex.Message}"; }
        catch (Exception ex) { error = $"{ex.GetType().Name}: {ex.Message}"; }
        finally
        {
            string path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "VapePet_network.log");
            string line = $"{DateTimeOffset.Now:O} {url} HTTP={(status.HasValue ? (int)status.Value : 0)} ms={watch.ElapsedMilliseconds} VPN={(vpn ? "on" : "off-or-undetected")} {error}";
            try
            {
                lock (probeLogLock)
                {
                    if (File.Exists(path) && new FileInfo(path).Length >= 256 * 1024)
                        File.Move(path, path + ".old", true);
                    File.AppendAllText(path, line + Environment.NewLine);
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        return new ProbeResult(null, null, (int)watch.ElapsedMilliseconds);
    }
}
