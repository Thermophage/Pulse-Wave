using PulseRig.Models;
using Windows.Devices.Enumeration;
using Windows.Devices.Lights;
using WinColor = Windows.UI.Color;

namespace PulseRig.Services;

/// <summary>
/// Controls Windows Dynamic Lighting (LampArray) devices such as the Sapphire PURE B850A 5V_ARGB header.
/// Keeps LampArray instances open while active so Windows does not revert LEDs mid-session.
/// </summary>
public sealed class LampArrayService : IDisposable
{
    private sealed class LampEntry
    {
        public required string Id { get; init; }
        public required string Name { get; init; }
        public required LampArray Array { get; init; }
    }

    private readonly object _sync = new();
    private readonly List<LampEntry> _devices = new();

    public string Status { get; private set; } = "Scanning";

    public async Task RefreshAsync()
    {
        var selector = LampArray.GetDeviceSelector();
        var infos = await DeviceInformation.FindAllAsync(selector);

        var loaded = new List<LampEntry>();
        foreach (var info in infos)
        {
            try
            {
                var arr = await LampArray.FromIdAsync(info.Id);
                if (arr != null && arr.IsConnected)
                {
                    loaded.Add(new LampEntry
                    {
                        Id = $"lamparray:{info.Id}",
                        Name = info.Name,
                        Array = arr
                    });
                }
            }
            catch
            {
                // Skip inaccessible LampArray endpoint.
            }
        }

        lock (_sync)
        {
            _devices.Clear();
            _devices.AddRange(loaded);
            Status = _devices.Count > 0
                ? $"Connected ({_devices.Sum(d => d.Array.LampCount)} LEDs)"
                : "No LampArray devices";
        }
    }

    public List<LightingDeviceInfo> GetDeviceInfos()
    {
        lock (_sync)
        {
            return _devices.Select(d => new LightingDeviceInfo
            {
                Id = d.Id,
                Name = d.Name,
                Category = "Motherboard",
                Backend = "LampArray",
                LedCount = d.Array.LampCount,
                Connected = d.Array.IsConnected && d.Array.IsEnabled,
                HardwareModes = new List<string>()
            }).ToList();
        }
    }

    public bool SetColors(string deviceId, ReadOnlySpan<(byte R, byte G, byte B)> colors)
    {
        lock (_sync)
        {
            var entry = _devices.FirstOrDefault(d => string.Equals(d.Id, deviceId, StringComparison.OrdinalIgnoreCase));
            if (entry == null || !entry.Array.IsEnabled || colors.Length == 0)
                return false;

            try
            {
                int count = entry.Array.LampCount;
                if (colors.Length == 1)
                {
                    var (r, g, b) = colors[0];
                    entry.Array.SetColor(WinColor.FromArgb(255, r, g, b));
                    return true;
                }

                var winColors = new WinColor[count];
                var indices = new int[count];
                for (int i = 0; i < count; i++)
                {
                    var (r, g, b) = colors[i % colors.Length];
                    winColors[i] = WinColor.FromArgb(255, r, g, b);
                    indices[i] = i;
                }
                entry.Array.SetColorsForIndices(winColors, indices);
                return true;
            }
            catch
            {
                return false;
            }
        }
    }

    public void Dispose()
    {
        lock (_sync)
        {
            _devices.Clear();
        }
    }
}
