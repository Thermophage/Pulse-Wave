using PulseRig.Models;

namespace PulseRig.Services;

internal static class MonitorReadings
{
    public const string FpsId = "pulserig:game-fps";
    private static readonly MiniMonitorReading FpsReading =
        new(FpsId, "Game FPS", "Frame timing", "Frame rate", "FPS", "Gaming");

    public static MiniMonitorReading[] ForOverlay(SystemTelemetrySnapshot snapshot, MiniMonitorConfig widget,
        GameOverlayConfig overlay)
    {
        if (!overlay.UseWidgetReadings && overlay.Readings is { } independent)
            return independent;

        var selected = widget.Readings ?? snapshot.SuggestedWidgetReadings;
        return selected.Any(reading => reading.Id == FpsId) ? selected : [FpsReading, ..selected];
    }

    public static SystemTelemetrySnapshot WithGameFps(SystemTelemetrySnapshot snapshot, double? fps)
    {
        var live = snapshot.Sensors.Where(sensor => sensor.Value.HasValue).ToArray();
        SensorReading? Find(string category, string type) =>
            live.FirstOrDefault(sensor => sensor.Category == category && sensor.SensorType == type);

        var fan = live.FirstOrDefault(sensor =>
                sensor.SensorType == "Fan" && sensor.Name.Contains("cpu", StringComparison.OrdinalIgnoreCase))
            ?? Find("Motherboard", "Fan")
            ?? live.FirstOrDefault(sensor => sensor.SensorType == "Fan");
        SensorReading?[] preferred = [Find("Cpu", "Temperature"), Find("Gpu", "Temperature"), Find("Gpu", "Load"), fan];
        var suggested = preferred.OfType<SensorReading>().Concat(live)
            .DistinctBy(sensor => sensor.Id)
            .Take(4)
            .Select(sensor => new MiniMonitorReading(sensor.Id, sensor.Name, sensor.HardwareName,
                sensor.SensorType, sensor.Unit, sensor.Category))
            .ToArray();

        return snapshot with
        {
            SuggestedWidgetReadings = suggested,
            Sensors = [new SensorReading
            {
                Id = FpsId,
                Name = FpsReading.Name,
                HardwareName = FpsReading.HardwareName,
                Category = FpsReading.Category!,
                SensorType = FpsReading.SensorType!,
                Unit = FpsReading.Unit!,
                Value = fps
            }, ..snapshot.Sensors]
        };
    }
}
