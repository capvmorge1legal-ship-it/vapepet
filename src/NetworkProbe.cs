using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Threading.Tasks;

partial class VapePet
{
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
            // The Windows curl transport has working TLS through the local VPN.
            var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "curl.exe"))
            {
                UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardOutput = true, RedirectStandardError = true
            };
            foreach (string argument in new[] { "-q", "-sS", "--max-time", (timeout / 1000d).ToString(CultureInfo.InvariantCulture),
                "-A", "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36",
                "-w", "\n%{http_code}" })
                start.ArgumentList.Add(argument);
            if (!readBody) { start.ArgumentList.Add("-o"); start.ArgumentList.Add("NUL"); }
            start.ArgumentList.Add(url);
            using var process = Process.Start(start);
            var stdout = process.StandardOutput.ReadToEndAsync();
            var stderr = process.StandardError.ReadToEndAsync();
            await process.WaitForExitAsync().ConfigureAwait(false);
            string output = await stdout.ConfigureAwait(false);
            error = (await stderr.ConfigureAwait(false)).Trim();
            int separator = output.LastIndexOf('\n');
            if (separator >= 0 && int.TryParse(output.AsSpan(separator + 1).Trim(), out int code) && code >= 100 && code <= 599)
                status = (HttpStatusCode)code;
            if (!readBody && status.HasValue)
                return new ProbeResult(status, null, (int)watch.ElapsedMilliseconds);
            if (process.ExitCode != 0 || !status.HasValue || (int)status < 200 || (int)status >= 300)
                return new ProbeResult(null, null, (int)watch.ElapsedMilliseconds);
            string body = output[..separator];
            validate?.Invoke(body);
            return new ProbeResult(status, body, (int)watch.ElapsedMilliseconds);
        }
        catch (Exception ex) { error = $"{ex.GetType().Name}: {ex.Message}; {ex.GetBaseException().Message}"; }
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
