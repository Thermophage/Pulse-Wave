using PulseRig.Services;

namespace PulseRig;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        if (args.Any(a => string.Equals(a, "--self-test", StringComparison.OrdinalIgnoreCase)))
        {
            RunSelfTest();
            return;
        }

        using var mutex = new Mutex(true, "PulseRig_SingleInstance_Lock", out var createdNew);
        if (!createdNew)
        {
            MessageBox.Show(
                "PulseRig is already running in the system tray.",
                "PulseRig",
                MessageBoxButtons.OK,
                MessageBoxIcon.Information);
            return;
        }

        ApplicationConfiguration.Initialize();
        bool startMinimized = args.Any(a => string.Equals(a, "--minimized", StringComparison.OrdinalIgnoreCase));
        Application.Run(new MainForm(startMinimized));
    }

    private static void RunSelfTest()
    {
        var cfgSvc = new ConfigService();
        var cfg = cfgSvc.Load();
        using var hw = new HardwareMonitorService();
        hw.Open();

        using var lamp = new LampArrayService();
        lamp.RefreshAsync().GetAwaiter().GetResult();

        using var openRgb = new OpenRgbClient();
        openRgb.EnsureConnected(cfg.OpenRgbHost, cfg.OpenRgbPort, forceNow: true);

        var lighting = new LightingEngine(lamp, openRgb);
        var snap = hw.Poll(cfg.ActiveProfile, new Dictionary<string, string>
        {
            ["lampArray"] = lamp.Status,
            ["openRgb"] = openRgb.Status
        });

        Console.WriteLine($"Config: {cfgSvc.ConfigPath} (Theme={cfg.Theme}, Profiles={cfg.Profiles.Count})");
        Console.WriteLine($"Sensors: {snap.Sensors.Count}, Controllable Fans: {snap.Fans.Count}");
        Console.WriteLine($"LampArray: {lamp.Status}");
        Console.WriteLine($"OpenRGB: {openRgb.Status}");
        Console.WriteLine($"Lighting Devices: {lighting.GetAllDevices().Count}");
        foreach (var d in lighting.GetAllDevices())
        {
            Console.WriteLine($"  - [{d.Backend}] {d.Name} ({d.Category}, {d.LedCount} LEDs, modes={d.HardwareModes.Count})");
        }
        foreach (var f in snap.Fans)
        {
            Console.WriteLine($"  - Fan [{f.Category}] {f.DefaultName}: {f.CurrentRpm?.ToString("0") ?? "-"} RPM @ {f.CurrentPercent?.ToString("0") ?? "-"}%");
        }

        // Verify curve interpolation edge cases.
        var curvePts = cfg.Profiles[0].FanRules.Values.FirstOrDefault()?.Points ?? new()
        {
            new() { Temp = 35, Percent = 30 },
            new() { Temp = 55, Percent = 50 },
            new() { Temp = 85, Percent = 100 }
        };
        var low = FanCurveEngine.EvaluateCurve(curvePts, 25);
        var mid = FanCurveEngine.EvaluateCurve(curvePts, 45);
        var high = FanCurveEngine.EvaluateCurve(curvePts, 95);
        if (Math.Abs(low - 30) > 0.01 || Math.Abs(mid - 40) > 0.01 || Math.Abs(high - 100) > 0.01)
            throw new InvalidOperationException($"Curve math mismatch: {low}, {mid}, {high}");

        Console.WriteLine("SELF-TEST PASSED");
    }
}
