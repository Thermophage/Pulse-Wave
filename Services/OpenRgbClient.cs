using System.Net.Sockets;
using System.Text;
using PulseRig.Models;

namespace PulseRig.Services;

/// <summary>
/// Lightweight OpenRGB SDK (Protocol v4) TCP client for Corsair DDR5 RAM and Gigabyte GPU RGB.
/// </summary>
public sealed class OpenRgbClient : IDisposable
{
    public sealed class OpenRgbMode
    {
        public int Index { get; init; }
        public string Name { get; init; } = "";
        public int Value { get; init; }
        public uint Flags { get; init; }
        public uint SpeedMin { get; init; }
        public uint SpeedMax { get; init; }
        public uint BrightnessMin { get; init; }
        public uint BrightnessMax { get; init; }
        public uint ColorsMin { get; init; }
        public uint ColorsMax { get; init; }
        public uint Speed { get; set; }
        public uint Brightness { get; set; }
        public uint Direction { get; set; }
        public uint ColorMode { get; set; }
        public List<uint> Colors { get; set; } = new();
    }

    public sealed class OpenRgbController
    {
        public int Index { get; init; }
        public string Name { get; init; } = "";
        public string Vendor { get; init; } = "";
        public string Category { get; init; } = "Other";
        public string Location { get; init; } = "";
        public int LedCount { get; init; }
        public int ActiveMode { get; set; }
        public List<OpenRgbMode> Modes { get; init; } = new();
    }

    private readonly object _sync = new();
    private TcpClient? _client;
    private NetworkStream? _stream;
    private string _host = "127.0.0.1";
    private int _port = 6742;
    private readonly List<OpenRgbController> _controllers = new();
    private DateTimeOffset _lastReconnectAttempt = DateTimeOffset.MinValue;

    public string Status { get; private set; } = "Not connected";
    public bool IsConnected => _client?.Connected == true && _stream != null;

    public IReadOnlyList<OpenRgbController> Controllers
    {
        get
        {
            lock (_sync) return _controllers.ToList();
        }
    }

    public bool EnsureConnected(string host = "127.0.0.1", int port = 6742, bool forceNow = false)
    {
        lock (_sync)
        {
            _host = host;
            _port = port;
            if (IsConnected) return true;

            if (!forceNow && (DateTimeOffset.UtcNow - _lastReconnectAttempt).TotalSeconds < 5)
                return false;

            _lastReconnectAttempt = DateTimeOffset.UtcNow;
            DisconnectInternal();

            try
            {
                _client = new TcpClient { ReceiveTimeout = 2000, SendTimeout = 2000, NoDelay = true };
                _client.Connect(host, port);
                _stream = _client.GetStream();

                // Negotiate protocol v4 and register client name.
                SendPacket(0, 40, BitConverter.GetBytes(4u));
                ReadPacket();
                SendPacket(0, 50, Encoding.ASCII.GetBytes("PulseRig\0"));

                RefreshControllersInternal();
                Status = $"Connected ({_controllers.Count} devices)";
                return true;
            }
            catch (Exception ex)
            {
                Status = $"Offline ({ex.GetType().Name})";
                DisconnectInternal();
                return false;
            }
        }
    }

    public List<LightingDeviceInfo> GetDeviceInfos()
    {
        lock (_sync)
        {
            return _controllers.Select(c => new LightingDeviceInfo
            {
                Id = $"openrgb:{c.Index}",
                Name = c.Name,
                Category = c.Category,
                Backend = "OpenRGB",
                LedCount = c.LedCount,
                Connected = IsConnected,
                HardwareModes = c.Modes.Select(m => m.Name).ToList()
            }).ToList();
        }
    }

    public bool UpdateLeds(int controllerIndex, ReadOnlySpan<(byte R, byte G, byte B)> colors)
    {
        lock (_sync)
        {
            if (!IsConnected) return false;
            try
            {
                var ctrl = _controllers.FirstOrDefault(c => c.Index == controllerIndex);
                if (ctrl == null) return false;

                var count = Math.Max(ctrl.LedCount, colors.Length);
                var payloadLen = 4 + 2 + count * 4;
                var buf = new byte[payloadLen];
                BitConverter.TryWriteBytes(buf.AsSpan(0, 4), (uint)payloadLen);
                BitConverter.TryWriteBytes(buf.AsSpan(4, 2), (ushort)count);

                for (int i = 0; i < count; i++)
                {
                    var (r, g, b) = colors[i % colors.Length];
                    var off = 6 + i * 4;
                    buf[off] = r;
                    buf[off + 1] = g;
                    buf[off + 2] = b;
                    buf[off + 3] = 0;
                }

                SendPacket((uint)controllerIndex, 1050, buf);
                return true;
            }
            catch
            {
                DisconnectInternal();
                Status = "Disconnected";
                return false;
            }
        }
    }

    public bool SetDirectMode(int controllerIndex)
    {
        lock (_sync)
        {
            if (!IsConnected) return false;
            try
            {
                var ctrl = _controllers.FirstOrDefault(c => c.Index == controllerIndex);
                if (ctrl == null) return false;
                var directMode = ctrl.Modes.FirstOrDefault(m =>
                    string.Equals(m.Name, "Direct", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(m.Name, "Static", StringComparison.OrdinalIgnoreCase));

                if (directMode != null)
                {
                    return SetHardwareMode(controllerIndex, directMode.Name, null, 99, 0);
                }

                SendPacket((uint)controllerIndex, 1102, Array.Empty<byte>());
                return true;
            }
            catch
            {
                DisconnectInternal();
                return false;
            }
        }
    }

    public bool SetHardwareMode(int controllerIndex, string modeName, (byte R, byte G, byte B)? color, int brightnessPct, int speedPct)
    {
        lock (_sync)
        {
            if (!IsConnected) return false;
            try
            {
                var ctrl = _controllers.FirstOrDefault(c => c.Index == controllerIndex);
                var mode = ctrl?.Modes.FirstOrDefault(m => string.Equals(m.Name, modeName, StringComparison.OrdinalIgnoreCase));
                if (ctrl == null || mode == null) return false;

                var spd = mode.SpeedMax > mode.SpeedMin
                    ? (uint)Math.Round(mode.SpeedMin + (speedPct / 100.0) * (mode.SpeedMax - mode.SpeedMin))
                    : mode.Speed;

                var bri = mode.BrightnessMax > mode.BrightnessMin
                    ? (uint)Math.Round(mode.BrightnessMin + (brightnessPct / 100.0) * (mode.BrightnessMax - mode.BrightnessMin))
                    : mode.Brightness;

                var cols = new List<uint>(mode.Colors);
                if (color.HasValue)
                {
                    uint packed = (uint)(color.Value.R | (color.Value.G << 8) | (color.Value.B << 16));
                    if (cols.Count == 0 && mode.ColorsMax > 0) cols.Add(packed);
                    else if (cols.Count > 0) cols[0] = packed;
                }

                using var ms = new MemoryStream();
                using var bw = new BinaryWriter(ms, Encoding.UTF8, leaveOpen: true);
                bw.Write(0u); // placeholder data_size
                bw.Write(mode.Index);
                WriteLenString(bw, mode.Name);
                bw.Write(mode.Value);
                bw.Write(mode.Flags);
                bw.Write(mode.SpeedMin);
                bw.Write(mode.SpeedMax);
                bw.Write(mode.BrightnessMin);
                bw.Write(mode.BrightnessMax);
                bw.Write(mode.ColorsMin);
                bw.Write(mode.ColorsMax);
                bw.Write(spd);
                bw.Write(bri);
                bw.Write(mode.Direction);
                bw.Write(mode.ColorMode);
                bw.Write((ushort)cols.Count);
                foreach (var c in cols) bw.Write(c);
                bw.Flush();

                var bytes = ms.ToArray();
                BitConverter.TryWriteBytes(bytes.AsSpan(0, 4), (uint)bytes.Length);
                SendPacket((uint)controllerIndex, 1101, bytes);
                ctrl.ActiveMode = mode.Index;
                return true;
            }
            catch
            {
                DisconnectInternal();
                return false;
            }
        }
    }

    private void RefreshControllersInternal()
    {
        _controllers.Clear();
        SendPacket(0, 0, Array.Empty<byte>());
        var (_, _, cntData) = ReadPacket();
        var count = cntData.Length >= 4 ? BitConverter.ToUInt32(cntData, 0) : 0;

        for (int i = 0; i < count; i++)
        {
            SendPacket((uint)i, 1, BitConverter.GetBytes(4u));
            var (_, _, d) = ReadPacket();
            if (d.Length < 16) continue;
            _controllers.Add(ParseController(i, d));
        }
    }

    private static OpenRgbController ParseController(int index, byte[] d)
    {
        int off = 4; // skip data_size
        int devType = BitConverter.ToInt32(d, off);
        off += 4;

        string ReadStr()
        {
            ushort len = BitConverter.ToUInt16(d, off);
            off += 2;
            var s = Encoding.UTF8.GetString(d, off, len).TrimEnd('\0');
            off += len;
            return s;
        }

        var name = ReadStr();
        var vendor = ReadStr();
        _ = ReadStr(); // desc
        _ = ReadStr(); // ver
        _ = ReadStr(); // serial
        var location = ReadStr();

        ushort numModes = BitConverter.ToUInt16(d, off); off += 2;
        int activeMode = BitConverter.ToInt32(d, off); off += 4;

        var modes = new List<OpenRgbMode>();
        for (int m = 0; m < numModes; m++)
        {
            var mName = ReadStr();
            int mVal = BitConverter.ToInt32(d, off); off += 4;
            uint mFlags = BitConverter.ToUInt32(d, off); off += 4;
            uint spdMin = BitConverter.ToUInt32(d, off); off += 4;
            uint spdMax = BitConverter.ToUInt32(d, off); off += 4;
            uint briMin = BitConverter.ToUInt32(d, off); off += 4;
            uint briMax = BitConverter.ToUInt32(d, off); off += 4;
            uint colMin = BitConverter.ToUInt32(d, off); off += 4;
            uint colMax = BitConverter.ToUInt32(d, off); off += 4;
            uint spd = BitConverter.ToUInt32(d, off); off += 4;
            uint bri = BitConverter.ToUInt32(d, off); off += 4;
            uint dir = BitConverter.ToUInt32(d, off); off += 4;
            uint cMode = BitConverter.ToUInt32(d, off); off += 4;
            ushort numCols = BitConverter.ToUInt16(d, off); off += 2;
            var cols = new List<uint>();
            for (int c = 0; c < numCols; c++)
            {
                cols.Add(BitConverter.ToUInt32(d, off));
                off += 4;
            }

            modes.Add(new OpenRgbMode
            {
                Index = m,
                Name = mName,
                Value = mVal,
                Flags = mFlags,
                SpeedMin = spdMin,
                SpeedMax = spdMax,
                BrightnessMin = briMin,
                BrightnessMax = briMax,
                ColorsMin = colMin,
                ColorsMax = colMax,
                Speed = spd,
                Brightness = bri,
                Direction = dir,
                ColorMode = cMode,
                Colors = cols
            });
        }

        ushort numZones = BitConverter.ToUInt16(d, off); off += 2;
        int zoneLedSum = 0;
        for (int z = 0; z < numZones; z++)
        {
            if (off + 2 > d.Length) break;
            _ = ReadStr(); // zone name
            if (off + 18 > d.Length) break;
            off += 4; // type
            off += 4; // min
            off += 4; // max
            int zCount = (int)BitConverter.ToUInt32(d, off); off += 4;
            ushort matLen = BitConverter.ToUInt16(d, off); off += 2;
            off += matLen;
            zoneLedSum += Math.Max(0, zCount);
        }

        int ledCount = zoneLedSum;
        if (off + 2 <= d.Length)
        {
            ushort numLeds = BitConverter.ToUInt16(d, off);
            if (numLeds > 0) ledCount = numLeds;
        }

        var category = devType switch
        {
            0 => "Motherboard",
            1 => "Memory",
            2 => "Gpu",
            3 => "Motherboard",
            4 => "Storage",
            _ => "Other"
        };

        return new OpenRgbController
        {
            Index = index,
            Name = name,
            Vendor = vendor,
            Category = category,
            Location = location,
            LedCount = Math.Max(1, ledCount),
            ActiveMode = activeMode,
            Modes = modes
        };
    }

    private static void WriteLenString(BinaryWriter bw, string value)
    {
        var bytes = Encoding.UTF8.GetBytes(value + '\0');
        bw.Write((ushort)bytes.Length);
        bw.Write(bytes);
    }

    private void SendPacket(uint devIdx, uint pktId, byte[] payload)
    {
        if (_stream == null) throw new InvalidOperationException("Not connected");
        var pkt = new byte[16 + payload.Length];
        pkt[0] = (byte)'O';
        pkt[1] = (byte)'R';
        pkt[2] = (byte)'G';
        pkt[3] = (byte)'B';
        BitConverter.TryWriteBytes(pkt.AsSpan(4, 4), devIdx);
        BitConverter.TryWriteBytes(pkt.AsSpan(8, 4), pktId);
        BitConverter.TryWriteBytes(pkt.AsSpan(12, 4), (uint)payload.Length);
        if (payload.Length > 0)
            Buffer.BlockCopy(payload, 0, pkt, 16, payload.Length);
        _stream.Write(pkt, 0, pkt.Length);
    }

    private (uint DevIdx, uint PktId, byte[] Data) ReadPacket()
    {
        var hdr = ReadExact(16);
        uint devIdx = BitConverter.ToUInt32(hdr, 4);
        uint pktId = BitConverter.ToUInt32(hdr, 8);
        uint size = BitConverter.ToUInt32(hdr, 12);
        var data = size > 0 ? ReadExact((int)size) : Array.Empty<byte>();
        return (devIdx, pktId, data);
    }

    private byte[] ReadExact(int count)
    {
        if (_stream == null) throw new InvalidOperationException("Not connected");
        var buf = new byte[count];
        int read = 0;
        while (read < count)
        {
            int n = _stream.Read(buf, read, count - read);
            if (n <= 0) throw new EndOfStreamException();
            read += n;
        }
        return buf;
    }

    private void DisconnectInternal()
    {
        try { _stream?.Dispose(); } catch { }
        try { _client?.Dispose(); } catch { }
        _stream = null;
        _client = null;
    }

    public void Dispose()
    {
        lock (_sync)
        {
            DisconnectInternal();
        }
    }
}
