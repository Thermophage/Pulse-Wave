using System.Text.Json;
using PulseRig.Models;

namespace PulseRig.Services;

/// <summary>
/// Loads and persists PulseRig configuration and profiles in %APPDATA%\PulseRig\config.json.
/// </summary>
public sealed class ConfigService
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private readonly string _configPath;

    public ConfigService()
    {
        var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "PulseRig");
        Directory.CreateDirectory(dir);
        _configPath = Path.Combine(dir, "config.json");
    }

    public string ConfigPath => _configPath;

    public AppConfig Load()
    {
        if (File.Exists(_configPath))
        {
            try
            {
                var json = File.ReadAllText(_configPath);
                var cfg = JsonSerializer.Deserialize<AppConfig>(json, JsonOpts);
                if (cfg != null && cfg.Profiles.Count > 0)
                    return EnsureDefaultProfiles(cfg);
            }
            catch
            {
                // Fall back to fresh default config if corrupted.
            }
        }

        var fresh = CreateDefaultConfig();
        Save(fresh);
        return fresh;
    }

    public void Save(AppConfig config)
    {
        var json = JsonSerializer.Serialize(config, JsonOpts);
        File.WriteAllText(_configPath, json);
    }

    private static AppConfig CreateDefaultConfig()
    {
        var cfg = new AppConfig
        {
            Theme = "neon-rider",
            ActiveProfile = "Balanced",
            PollIntervalMs = 1000,
            MinimizeToTray = true,
            StartMinimized = false,
            StartWithWindows = false,
            CustomLabels = new Dictionary<string, string>
            {
                ["/lpc/nct6799d/0/control/1"] = "Case / Radiator Fan 1",
                ["/lpc/nct6799d/0/control/2"] = "Case / Radiator Fan 2",
                ["/lpc/nct6799d/0/control/6"] = "Pump / High-RPM Header",
                ["/gpu-nvidia/0/control/1"] = "RTX 4080 Fan Pair A",
                ["/gpu-nvidia/0/control/2"] = "RTX 4080 Fan 3"
            }
        };

        return EnsureDefaultProfiles(cfg);
    }

    private static AppConfig EnsureDefaultProfiles(AppConfig cfg)
    {
        cfg.MiniMonitor ??= new();
        cfg.GameOverlay ??= new();
        cfg.MiniMonitor = cfg.MiniMonitor with
        {
            Columns = Math.Clamp(cfg.MiniMonitor.Columns, 1, 8),
            VisibleRows = Math.Clamp(cfg.MiniMonitor.VisibleRows, 1, 8),
            TileLabels = cfg.MiniMonitor.TileLabels ?? new()
        };

        if (cfg.Profiles.All(p => !string.Equals(p.Name, "Balanced", StringComparison.OrdinalIgnoreCase)))
        {
            cfg.Profiles.Add(new ProfileConfig
            {
                Name = "Balanced",
                LightingSyncAll = true,
                MasterLighting = new LightingDeviceConfig
                {
                    DeviceId = "master",
                    Effect = "NeonWave",
                    PrimaryColor = "#5CE1E6",
                    SecondaryColor = "#FF6EC7",
                    Brightness = 85,
                    Speed = 40
                }
            });
        }

        if (cfg.Profiles.All(p => !string.Equals(p.Name, "Silent", StringComparison.OrdinalIgnoreCase)))
        {
            cfg.Profiles.Add(new ProfileConfig
            {
                Name = "Silent",
                LightingSyncAll = true,
                MasterLighting = new LightingDeviceConfig
                {
                    DeviceId = "master",
                    Effect = "Breathing",
                    PrimaryColor = "#5CE1E6",
                    SecondaryColor = "#7B61FF",
                    Brightness = 45,
                    Speed = 20
                }
            });
        }

        if (cfg.Profiles.All(p => !string.Equals(p.Name, "Gaming", StringComparison.OrdinalIgnoreCase)))
        {
            cfg.Profiles.Add(new ProfileConfig
            {
                Name = "Gaming",
                LightingSyncAll = true,
                MasterLighting = new LightingDeviceConfig
                {
                    DeviceId = "master",
                    Effect = "TempReactive",
                    PrimaryColor = "#5CE1E6",
                    SecondaryColor = "#FF6EC7",
                    Brightness = 95,
                    Speed = 55,
                    TempSensorId = "/amdcpu/0/temperature/2",
                    TempCoolC = 45,
                    TempHotC = 82
                }
            });
        }

        if (cfg.Profiles.All(p => !string.Equals(p.Name, "Stealth", StringComparison.OrdinalIgnoreCase)))
        {
            cfg.Profiles.Add(new ProfileConfig
            {
                Name = "Stealth",
                LightingSyncAll = true,
                MasterLighting = new LightingDeviceConfig
                {
                    DeviceId = "master",
                    Effect = "Off",
                    PrimaryColor = "#000000",
                    SecondaryColor = "#000000",
                    Brightness = 0,
                    Speed = 0
                }
            });
        }

        return cfg;
    }
}
