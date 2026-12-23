using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using Microsoft.VisualBasic.FileIO;

namespace PulseRig.Services;

internal sealed class GameFpsCapture : IDisposable
{
    private static readonly string Executable =
        Path.Combine(AppContext.BaseDirectory, "tools", "PresentMon", "PresentMon.exe");
    private readonly Process _process;
    private readonly string _session;
    private readonly FrameRateSampler _sampler = new();
    private volatile bool _stopping;

    public bool IsRunning => !_stopping && !_process.HasExited;
    public double? Fps => _stopping ? null : _sampler.Read(Stopwatch.GetTimestamp());

    private GameFpsCapture(Process process, string session)
    {
        _process = process;
        _session = session;
        process.BeginErrorReadLine();
        _ = Task.Run(ReadOutput);
    }

    public static GameFpsCapture? Start(int targetId, out string? error)
    {
        error = null;
        if (!File.Exists(Executable))
        {
            error = "PresentMon is missing from the PulseRig application folder.";
            return null;
        }

        var session = $"PulseRig-{Environment.ProcessId}-{Guid.NewGuid():N}";
        var info = StartInfo();
        info.RedirectStandardOutput = true;
        info.RedirectStandardError = true;
        foreach (string argument in new[]
        {
            "--process_id", targetId.ToString(CultureInfo.InvariantCulture),
            "--session_name", session, "--output_stdout", "--no_console_stats", "--v2_metrics",
            "--no_track_input", "--no_track_gpu", "--exclude_dropped", "--terminate_on_proc_exit"
        })
            info.ArgumentList.Add(argument);

        try
        {
            if (Process.Start(info) is { } process)
                return new GameFpsCapture(process, session);
        }
        catch (Win32Exception)
        {
            // The helper can be missing, incompatible, or blocked by Windows.
        }
        error = "PulseRig could not start PresentMon.";
        return null;
    }

    private static ProcessStartInfo StartInfo() => new(Executable)
    {
        UseShellExecute = false,
        CreateNoWindow = true
    };

    private void ReadOutput()
    {
        try
        {
            using var csv = new TextFieldParser(_process.StandardOutput) { HasFieldsEnclosedInQuotes = true };
            csv.SetDelimiters(",");
            while (!_stopping && !csv.EndOfData)
            {
                try
                {
                    if (csv.ReadFields() is { } row)
                        _sampler.Accept(row, Stopwatch.GetTimestamp());
                }
                catch (MalformedLineException)
                {
                    // Skip diagnostic or incomplete lines in the streaming output.
                }
            }
        }
        catch (IOException) { }
        catch (ObjectDisposedException) { }
    }

    public void Dispose()
    {
        if (_stopping)
            return;
        _stopping = true;
        Process? stopper = null;
        try
        {
            if (!_process.HasExited)
            {
                var stop = StartInfo();
                stop.ArgumentList.Add("--session_name");
                stop.ArgumentList.Add(_session);
                stop.ArgumentList.Add("--terminate_existing_session");
                stopper = Process.Start(stop);
            }
        }
        catch (Win32Exception) { }

        _ = Task.Run(() =>
        {
            using (stopper)
            using (_process)
            {
                try
                {
                    if (!_process.WaitForExit(1800))
                        _process.Kill();
                }
                catch (InvalidOperationException) { }
                catch (Win32Exception) { }
            }
        });
    }
}

internal sealed class FrameRateSampler
{
    private static readonly long SampleLifetime = (long)(Stopwatch.Frequency * 1.5);
    private readonly object _sync = new();
    private readonly Dictionary<string, Queue<(long Timestamp, double Duration)>> _chains = new();
    private int _chainColumn = -1;
    private int _durationColumn = -1;

    public void Accept(string[] row, long timestamp)
    {
        if (row.Length > 0 && row[0].Equals("Application", StringComparison.OrdinalIgnoreCase))
        {
            _chainColumn = Array.FindIndex(row, column => column.Equals("SwapChainAddress", StringComparison.OrdinalIgnoreCase));
            _durationColumn = Array.FindIndex(row, column => column.Equals("DisplayedTime", StringComparison.OrdinalIgnoreCase));
            return;
        }
        if (_chainColumn < 0 || _durationColumn < 0 ||
            row.Length <= Math.Max(_chainColumn, _durationColumn) ||
            !double.TryParse(row[_durationColumn], NumberStyles.Float, CultureInfo.InvariantCulture, out double duration) ||
            !double.IsFinite(duration) || duration <= 0)
            return;

        lock (_sync)
        {
            if (!_chains.TryGetValue(row[_chainColumn], out var samples))
                _chains[row[_chainColumn]] = samples = new();
            samples.Enqueue((timestamp, duration));
            Trim(samples, timestamp);
        }
    }

    public double? Read(long timestamp)
    {
        lock (_sync)
        {
            Queue<(long Timestamp, double Duration)>? primary = null;
            foreach (var (chain, samples) in _chains)
            {
                Trim(samples, timestamp);
                if (samples.Count == 0)
                    _chains.Remove(chain);
                else if (primary == null || samples.Count > primary.Count)
                    primary = samples;
            }
            return primary is { Count: >= 2 }
                ? Math.Round(1000 * primary.Count / primary.Sum(sample => sample.Duration))
                : null;
        }
    }

    private static void Trim(Queue<(long Timestamp, double Duration)> samples, long now)
    {
        while (samples.TryPeek(out var first) && (now - first.Timestamp > SampleLifetime || samples.Count > 2048))
            samples.Dequeue();
    }
}
