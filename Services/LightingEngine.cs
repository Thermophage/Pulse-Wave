using PulseRig.Models;

namespace PulseRig.Services;

/// <summary>
/// Coordinates RGB effects across Windows LampArray (Motherboard ARGB) and OpenRGB SDK (Corsair RAM, Gigabyte GPU).
/// </summary>
public sealed class LightingEngine
{
    private readonly LampArrayService _lampArray;
    private readonly OpenRgbClient _openRgb;
    private readonly Dictionary<string, string> _lastStaticSignature = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _inHardwareMode = new(StringComparer.OrdinalIgnoreCase);
    private double _phase;

    public LightingEngine(LampArrayService lampArray, OpenRgbClient openRgb)
    {
        _lampArray = lampArray;
        _openRgb = openRgb;
    }

    public List<LightingDeviceInfo> GetAllDevices()
    {
        var list = new List<LightingDeviceInfo>();
        list.AddRange(_lampArray.GetDeviceInfos());
        list.AddRange(_openRgb.GetDeviceInfos());
        return list;
    }

    public void InvalidateCache() => _lastStaticSignature.Clear();

    public void Tick(ProfileConfig profile, SystemTelemetrySnapshot snapshot, double deltaSeconds)
    {
        _phase = (_phase + deltaSeconds) % 10000.0;
        var devices = GetAllDevices();

        foreach (var dev in devices)
        {
            var cfg = ResolveDeviceConfig(profile, dev);
            ApplyToDevice(dev, cfg, snapshot);
        }
    }

    private static LightingDeviceConfig ResolveDeviceConfig(ProfileConfig profile, LightingDeviceInfo dev)
    {
        if (profile.LightingSyncAll)
        {
            return profile.MasterLighting;
        }

        if (profile.DeviceLighting.TryGetValue(dev.Id, out var specific))
        {
            return specific;
        }

        return profile.MasterLighting;
    }

    private void ApplyToDevice(LightingDeviceInfo dev, LightingDeviceConfig cfg, SystemTelemetrySnapshot snapshot)
    {
        var c1 = ParseHex(cfg.PrimaryColor, (92, 225, 230));
        var c2 = ParseHex(cfg.SecondaryColor, (255, 110, 199));
        double bri = Math.Clamp(cfg.Brightness, 0, 100) / 100.0;
        double speedHz = 0.25 + (Math.Clamp(cfg.Speed, 0, 100) / 100.0) * 2.2;

        if (cfg.Effect == "HardwareMode" && dev.Backend == "OpenRGB" && !string.IsNullOrWhiteSpace(cfg.HardwareModeName))
        {
            var sig = $"HW:{cfg.HardwareModeName}:{cfg.PrimaryColor}:{cfg.Brightness}:{cfg.Speed}";
            if (_lastStaticSignature.TryGetValue(dev.Id, out var prev) && prev == sig)
                return;

            var idx = int.Parse(dev.Id.Split(':')[1]);
            if (_openRgb.SetHardwareMode(idx, cfg.HardwareModeName, c1, cfg.Brightness, cfg.Speed))
            {
                _inHardwareMode.Add(dev.Id);
                _lastStaticSignature[dev.Id] = sig;
            }
            return;
        }

        if (_inHardwareMode.Remove(dev.Id) && dev.Backend == "OpenRGB" && int.TryParse(dev.Id.Split(':').LastOrDefault(), out var directIdx))
        {
            _openRgb.SetDirectMode(directIdx);
        }

        if (cfg.Effect is "Off" or "Static")
        {
            var target = cfg.Effect == "Off" ? ((byte)0, (byte)0, (byte)0) : Scale(c1, bri);
            var sig = $"STATIC:{target.Item1},{target.Item2},{target.Item3}";
            if (_lastStaticSignature.TryGetValue(dev.Id, out var prev) && prev == sig)
                return;

            var buf = new (byte R, byte G, byte B)[Math.Max(1, dev.LedCount)];
            Array.Fill(buf, target);
            if (WriteColors(dev, buf))
            {
                _lastStaticSignature[dev.Id] = sig;
            }
            return;
        }

        _lastStaticSignature.Remove(dev.Id);
        int count = Math.Max(1, dev.LedCount);
        var frame = new (byte R, byte G, byte B)[count];

        switch (cfg.Effect)
        {
            case "Breathing":
                var pulse = 0.12 + 0.88 * (0.5 - 0.5 * Math.Cos(_phase * speedHz * Math.PI));
                var bc = Scale(c1, bri * pulse);
                Array.Fill(frame, bc);
                break;

            case "Gradient":
                for (int i = 0; i < count; i++)
                {
                    double t = count == 1 ? 0.5 : (double)i / (count - 1);
                    frame[i] = Scale(Lerp(c1, c2, t), bri);
                }
                break;

            case "NeonWave":
                for (int i = 0; i < count; i++)
                {
                    double pos = count == 1 ? 0 : (double)i / count;
                    double wave = 0.5 + 0.5 * Math.Sin((pos * Math.PI * 2.0) - (_phase * speedHz * 2.0));
                    frame[i] = Scale(Lerp(c1, c2, wave), bri);
                }
                break;

            case "TempReactive":
                double temp = snapshot.Sensors
                    .FirstOrDefault(s => string.Equals(s.Id, cfg.TempSensorId, StringComparison.OrdinalIgnoreCase))?.Value
                    ?? snapshot.Sensors.FirstOrDefault(s => s.SensorType == "Temperature" && s.Value.HasValue)?.Value
                    ?? 45.0;
                double span = Math.Max(1.0, cfg.TempHotC - cfg.TempCoolC);
                double ratio = Math.Clamp((temp - cfg.TempCoolC) / span, 0.0, 1.0);
                var tc = Scale(Lerp(c1, c2, ratio), bri);
                Array.Fill(frame, tc);
                break;

            default:
                Array.Fill(frame, Scale(c1, bri));
                break;
        }

        WriteColors(dev, frame);
    }

    private bool WriteColors(LightingDeviceInfo dev, (byte R, byte G, byte B)[] colors)
    {
        if (dev.Backend == "LampArray")
        {
            return _lampArray.SetColors(dev.Id, colors);
        }

        if (dev.Backend == "OpenRGB" && int.TryParse(dev.Id.Split(':').LastOrDefault(), out var idx))
        {
            return _openRgb.UpdateLeds(idx, colors);
        }

        return false;
    }

    private static (byte R, byte G, byte B) Scale((byte R, byte G, byte B) c, double factor)
    {
        double f = Math.Clamp(factor, 0.0, 1.0);
        return ((byte)Math.Round(c.R * f), (byte)Math.Round(c.G * f), (byte)Math.Round(c.B * f));
    }

    private static (byte R, byte G, byte B) Lerp((byte R, byte G, byte B) a, (byte R, byte G, byte B) b, double t)
    {
        double u = Math.Clamp(t, 0.0, 1.0);
        return (
            (byte)Math.Round(a.R + (b.R - a.R) * u),
            (byte)Math.Round(a.G + (b.G - a.G) * u),
            (byte)Math.Round(a.B + (b.B - a.B) * u));
    }

    private static (byte R, byte G, byte B) ParseHex(string? hex, (byte R, byte G, byte B) fallback)
    {
        if (string.IsNullOrWhiteSpace(hex)) return fallback;
        var h = hex.Trim().TrimStart('#');
        if (h.Length == 8) h = h[2..];
        if (h.Length != 6) return fallback;
        if (byte.TryParse(h[0..2], System.Globalization.NumberStyles.HexNumber, null, out var r) &&
            byte.TryParse(h[2..4], System.Globalization.NumberStyles.HexNumber, null, out var g) &&
            byte.TryParse(h[4..6], System.Globalization.NumberStyles.HexNumber, null, out var b))
        {
            return (r, g, b);
        }
        return fallback;
    }
}
