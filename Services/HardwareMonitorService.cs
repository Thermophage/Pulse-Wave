using LibreHardwareMonitor.Hardware;
using PulseRig.Models;

namespace PulseRig.Services;

/// <summary>
/// Thread-safe wrapper around LibreHardwareMonitorLib for sensor polling and PWM fan control.
/// Restores all controlled fans back to BIOS/Auto on shutdown.
/// </summary>
public sealed class HardwareMonitorService : IDisposable
{
    private readonly object _sync = new();
    private readonly Computer _computer;
    private readonly Dictionary<string, IControl> _controls = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, double> _sensorValues = new(StringComparer.OrdinalIgnoreCase);
    private bool _opened;
    private string _status = "Initializing";

    public HardwareMonitorService()
    {
        _computer = new Computer
        {
            IsCpuEnabled = true,
            IsGpuEnabled = true,
            IsMemoryEnabled = true,
            IsMotherboardEnabled = true,
            IsControllerEnabled = false,
            IsStorageEnabled = true,
            IsNetworkEnabled = false
        };
    }

    public string Status => _status;

    public void Open()
    {
        lock (_sync)
        {
            if (_opened) return;
            _computer.Open();
            _opened = true;
            _status = "Connected (PawnIO + LHM)";
        }
    }

    public SystemTelemetrySnapshot Poll(string activeProfile, Dictionary<string, string> extraStatus)
    {
        lock (_sync)
        {
            if (!_opened) Open();

            var sensors = new List<SensorReading>();
            var fans = new List<FanChannelInfo>();
            _controls.Clear();
            _sensorValues.Clear();

            foreach (var hw in _computer.Hardware)
            {
                CollectHardware(hw, hw.HardwareType, hw.Name, sensors, fans);
            }

            var statusMap = new Dictionary<string, string>(extraStatus)
            {
                ["sensors"] = _status
            };

            return new SystemTelemetrySnapshot
            {
                Timestamp = DateTimeOffset.UtcNow,
                Sensors = sensors,
                Fans = fans,
                ActiveProfile = activeProfile,
                ProviderStatus = statusMap
            };
        }
    }

    public double? GetLatestSensorValue(string sensorId)
    {
        lock (_sync)
        {
            return _sensorValues.TryGetValue(sensorId, out var val) ? val : null;
        }
    }

    public bool SetFanPercent(string controlId, double percent)
    {
        lock (_sync)
        {
            if (!_controls.TryGetValue(controlId, out var ctrl))
                return false;

            var clamped = Math.Clamp(percent, ctrl.MinSoftwareValue, ctrl.MaxSoftwareValue);
            ctrl.SetSoftware((float)clamped);
            return true;
        }
    }

    public bool SetFanAuto(string controlId)
    {
        lock (_sync)
        {
            if (!_controls.TryGetValue(controlId, out var ctrl))
                return false;

            ctrl.SetDefault();
            return true;
        }
    }

    public void RestoreAllFansToAuto()
    {
        lock (_sync)
        {
            foreach (var ctrl in _controls.Values)
            {
                try
                {
                    ctrl.SetDefault();
                }
                catch
                {
                    // Best-effort restore during shutdown.
                }
            }
        }
    }

    private void CollectHardware(
        IHardware hw,
        HardwareType rootType,
        string rootName,
        List<SensorReading> sensors,
        List<FanChannelInfo> fans)
    {
        try
        {
            hw.Update();
        }
        catch
        {
            return;
        }

        var category = MapCategory(rootType);
        var fanSensors = new Dictionary<int, ISensor>();
        var controlSensors = new Dictionary<int, ISensor>();

        foreach (var s in hw.Sensors)
        {
            var id = s.Identifier.ToString();
            double? val = s.Value is float f && !float.IsNaN(f) && !float.IsInfinity(f)
                ? Math.Round(f, 2)
                : null;

            if (val.HasValue)
            {
                _sensorValues[id] = val.Value;
            }

            if (s.Control != null)
            {
                _controls[id] = s.Control;
            }

            sensors.Add(new SensorReading
            {
                Id = id,
                Name = s.Name,
                Category = category,
                HardwareName = rootName,
                SensorType = s.SensorType.ToString(),
                Value = val,
                Unit = GetUnit(s.SensorType),
                Controllable = s.Control != null,
                MinControl = s.Control?.MinSoftwareValue ?? 0,
                MaxControl = s.Control?.MaxSoftwareValue ?? 100
            });

            if (s.SensorType == SensorType.Fan)
                fanSensors[s.Index] = s;
            else if (s.SensorType == SensorType.Control && s.Control != null)
                controlSensors[s.Index] = s;
        }

        foreach (var kvp in controlSensors.OrderBy(k => k.Key))
        {
            var ctrlSensor = kvp.Value;
            var ctrl = ctrlSensor.Control!;
            fanSensors.TryGetValue(kvp.Key, out var rpmSensor);

            fans.Add(new FanChannelInfo
            {
                ControlId = ctrlSensor.Identifier.ToString(),
                RpmSensorId = rpmSensor?.Identifier.ToString(),
                DefaultName = ctrlSensor.Name,
                Category = category,
                HardwareName = hw.Name,
                CurrentRpm = rpmSensor?.Value is float r && !float.IsNaN(r) ? Math.Round(r, 0) : null,
                CurrentPercent = ctrlSensor.Value is float p && !float.IsNaN(p) ? Math.Round(p, 1) : null,
                MinPercent = ctrl.MinSoftwareValue,
                MaxPercent = ctrl.MaxSoftwareValue,
                ControlMode = ctrl.ControlMode.ToString()
            });
        }

        foreach (var sub in hw.SubHardware)
        {
            CollectHardware(sub, rootType, rootName, sensors, fans);
        }
    }

    private static string MapCategory(HardwareType type) => type switch
    {
        HardwareType.Cpu => "Cpu",
        HardwareType.Motherboard or HardwareType.SuperIO or HardwareType.Cooler or HardwareType.EmbeddedController => "Motherboard",
        HardwareType.GpuNvidia or HardwareType.GpuAmd or HardwareType.GpuIntel => "Gpu",
        HardwareType.Memory => "Memory",
        HardwareType.Storage => "Storage",
        _ => "Other"
    };

    private static string GetUnit(SensorType type) => type switch
    {
        SensorType.Temperature => "°C",
        SensorType.Fan => "RPM",
        SensorType.Control => "%",
        SensorType.Load => "%",
        SensorType.Level => "%",
        SensorType.Power => "W",
        SensorType.Clock => "MHz",
        SensorType.Voltage => "V",
        SensorType.Current => "A",
        SensorType.Data => "GB",
        SensorType.SmallData => "MB",
        SensorType.Throughput => "B/s",
        SensorType.Timing => "ns",
        SensorType.Frequency => "Hz",
        _ => ""
    };

    public void Dispose()
    {
        lock (_sync)
        {
            if (!_opened) return;
            RestoreAllFansToAuto();
            try
            {
                _computer.Close();
            }
            catch
            {
                // Ignore close failures on exit.
            }
            _opened = false;
        }
    }
}
