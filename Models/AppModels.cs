using System.Drawing;
using System.Text.Json.Serialization;

namespace PulseRig.Models;

public sealed record SensorReading
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    public required string Category { get; init; } // Cpu, Motherboard, Gpu, Memory, Storage
    public required string HardwareName { get; init; }
    public required string SensorType { get; init; } // Temperature, Fan, Control, Load, Power, Clock, Voltage, Data, SmallData, Level, Timing
    public double? Value { get; init; }
    public string Unit { get; init; } = "";
    public bool Controllable { get; init; }
    public double MinControl { get; init; }
    public double MaxControl { get; init; }
}

public sealed record FanChannelInfo
{
    public required string ControlId { get; init; }
    public string? RpmSensorId { get; init; }
    public required string DefaultName { get; init; }
    public required string Category { get; init; } // Motherboard, Gpu
    public required string HardwareName { get; init; }
    public double? CurrentRpm { get; init; }
    public double? CurrentPercent { get; init; }
    public double MinPercent { get; init; }
    public double MaxPercent { get; init; } = 100;
    public string ControlMode { get; init; } = "Default";
}

public sealed record SystemTelemetrySnapshot
{
    public DateTimeOffset Timestamp { get; init; } = DateTimeOffset.UtcNow;
    public List<SensorReading> Sensors { get; init; } = new();
    public List<FanChannelInfo> Fans { get; init; } = new();
    public string ActiveProfile { get; init; } = "Balanced";
    public Dictionary<string, string> ProviderStatus { get; init; } = new();
    public MiniMonitorReading[] SuggestedWidgetReadings { get; init; } = [];
}

public sealed record CurvePoint
{
    public double Temp { get; set; }
    public double Percent { get; set; }
}

public sealed class FanRuleConfig
{
    public string ControlId { get; set; } = "";
    public string CustomName { get; set; } = "";
    public string Mode { get; set; } = "Auto"; // Auto, Manual, Curve
    public double ManualPercent { get; set; } = 50;
    public string SourceSensorId { get; set; } = "/amdcpu/0/temperature/2";
    public string? SecondarySensorId { get; set; } // When set, uses max(primary, secondary)
    public double HysteresisC { get; set; } = 2.0;
    public double RampStepPercent { get; set; } = 6.0;
    public List<CurvePoint> Points { get; set; } = new()
    {
        new CurvePoint { Temp = 35, Percent = 30 },
        new CurvePoint { Temp = 55, Percent = 50 },
        new CurvePoint { Temp = 72, Percent = 75 },
        new CurvePoint { Temp = 85, Percent = 100 }
    };
}

public sealed class LightingDeviceInfo
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Category { get; set; } = ""; // Motherboard, Memory, Gpu
    public string Backend { get; set; } = ""; // LampArray, OpenRGB
    public int LedCount { get; set; }
    public bool Connected { get; set; }
    public List<string> HardwareModes { get; set; } = new();
}

public sealed class LightingDeviceConfig
{
    public string DeviceId { get; set; } = "";
    public string Effect { get; set; } = "Static"; // Off, Static, Breathing, NeonWave, Gradient, TempReactive, HardwareMode
    public string PrimaryColor { get; set; } = "#5CE1E6";
    public string SecondaryColor { get; set; } = "#FF6EC7";
    public string? HardwareModeName { get; set; }
    public int Brightness { get; set; } = 85; // 0..100
    public int Speed { get; set; } = 45;      // 0..100
    public string TempSensorId { get; set; } = "/amdcpu/0/temperature/2";
    public double TempCoolC { get; set; } = 40;
    public double TempHotC { get; set; } = 80;
}

public sealed class ProfileConfig
{
    public string Name { get; set; } = "Balanced";
    public Dictionary<string, FanRuleConfig> FanRules { get; set; } = new();
    public bool LightingSyncAll { get; set; } = false;
    public LightingDeviceConfig MasterLighting { get; set; } = new()
    {
        DeviceId = "master",
        Effect = "NeonWave",
        PrimaryColor = "#5CE1E6",
        SecondaryColor = "#FF6EC7",
        Brightness = 85,
        Speed = 40
    };
    public Dictionary<string, LightingDeviceConfig> DeviceLighting { get; set; } = new();
}

public sealed class AppConfig
{
    public string Theme { get; set; } = "neon-rider"; // neon-rider, afterglow, minimal-dark, clean-light
    public string ActiveProfile { get; set; } = "Balanced";
    public int PollIntervalMs { get; set; } = 1000;
    public bool MinimizeToTray { get; set; } = true;
    public bool StartMinimized { get; set; } = false;
    public bool StartWithWindows { get; set; } = false;
    public string OpenRgbHost { get; set; } = "127.0.0.1";
    public int OpenRgbPort { get; set; } = 6742;
    public Dictionary<string, string> CustomLabels { get; set; } = new();
    public List<ProfileConfig> Profiles { get; set; } = new();
    public MiniMonitorConfig MiniMonitor { get; set; } = new();
    public GameOverlayConfig GameOverlay { get; set; } = new();
}

public sealed record GameOverlayConfig
{
    public const int MaxInset = 4096;
    public bool UseWidgetReadings { get; init; } = true;
    public MiniMonitorReading[]? Readings { get; init; }
    public string Corner { get; init; } = "top-left";
    public int HorizontalInset { get; init; } = 8;
    public int VerticalInset { get; init; } = 8;

    public Point PositionIn(Rectangle gameArea, Size overlaySize)
    {
        var horizontal = Math.Max(0, gameArea.Width - overlaySize.Width);
        var vertical = Math.Max(0, gameArea.Height - overlaySize.Height);
        var x = Math.Clamp(HorizontalInset, 0, horizontal);
        var y = Math.Clamp(VerticalInset, 0, vertical);
        return new Point(
            gameArea.Left + (Corner is "top-right" or "bottom-right" ? horizontal - x : x),
            gameArea.Top + (Corner is "bottom-left" or "bottom-right" ? vertical - y : y));
    }
}

public sealed record MiniMonitorConfig
{
    public int Columns { get; init; } = 2;
    public int VisibleRows { get; init; } = 2;
    public bool AlwaysOnTop { get; init; }
    // Null uses the suggested readings. An empty array means the user cleared the selection.
    public MiniMonitorReading[]? Readings { get; init; }
    public MiniMonitorBounds? Bounds { get; init; }
    public Dictionary<string, string> TileLabels { get; init; } = new();
}

internal sealed record MiniMonitorLabelChange(string Id, string? Label);

public sealed record MiniMonitorReading(
    string Id,
    string Name,
    string HardwareName,
    string? SensorType = null,
    string? Unit = null,
    string? Category = null);

public sealed record MiniMonitorBounds(int X, int Y, int Width, int Height);

public sealed record UiBootstrapState
{
    public required AppConfig Config { get; init; }
    public required List<LightingDeviceInfo> LightingDevices { get; init; }
    public required SystemTelemetrySnapshot Telemetry { get; init; }
}

[JsonSerializable(typeof(UiBootstrapState))]
[JsonSerializable(typeof(SystemTelemetrySnapshot))]
[JsonSerializable(typeof(AppConfig))]
[JsonSerializable(typeof(ProfileConfig))]
[JsonSerializable(typeof(FanRuleConfig))]
[JsonSerializable(typeof(LightingDeviceConfig))]
[JsonSerializable(typeof(List<LightingDeviceInfo>))]
internal partial class AppJsonContext : JsonSerializerContext
{
}
