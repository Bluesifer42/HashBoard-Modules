using System.IO;
using System.Net;
using System.Net.Sockets;

namespace HashBoard.Lights;

/// <summary>A pretend OpenRGB with one pretend laptop keyboard, for the checks: it speaks the same protocol on this PC and touches no lights.</summary>
public sealed class PretendOpenRgb : ILightEngine, IDisposable
{
    readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    readonly List<TcpClient> _clients = new();
    readonly OpenRgbMode[] _modes =
    {
        new("Static", 0, 304, 0, 0, 0, 3, 0, 0, 0, 0, 0, 1, Array.Empty<uint>()), new("Breathing", 1, 305, 1, 3, 0, 3, 0, 0, 2, 3, 0, 1, Array.Empty<uint>()),
        new("Color Cycle", 2, 273, 1, 3, 0, 3, 0, 0, 2, 3, 0, 0, Array.Empty<uint>()), new("Strobing", 10, 304, 0, 0, 0, 3, 0, 0, 0, 3, 0, 1, Array.Empty<uint>()),
    };
    uint _colour;

    public PretendOpenRgb()
    {
        _listener.Start();
        _ = Task.Run(Serve);
    }

    public bool Here { get; set; } = true;
    public bool Keyboard { get; set; } = true;
    /// <summary>Takes no changes.</summary>
    public bool Refuse { get; set; }
    public string Problem => Here ? "" : "OpenRGB isn't here yet.";
    public int? Port() => Here ? ((IPEndPoint)_listener.LocalEndpoint).Port : null;
    public Task<string?> GetAsync() { Here = true; return Task.FromResult<string?>(null); }

    /// <summary>How many times something was changed, and what the keyboard shows.</summary>
    public int Changes { get; private set; }
    /// <summary>How many colours came, and the darkest and lightest since the last Watch.</summary>
    public int Painted { get; private set; }
    public int Darkest { get; private set; } = 255;
    public int Lightest { get; private set; }
    public void Watch() { Painted = Lightest = 0; Darkest = 255; }
    public int Active { get; private set; }
    public string Effect => _modes[Active].Name;
    public int Level => (int)_modes[Active].Brightness;
    public int Speed => (int)_modes[Active].Speed;
    public string Colour => $"#{_colour & 0xFF:X2}{_colour >> 8 & 0xFF:X2}{_colour >> 16 & 0xFF:X2}";

    /// <summary>Drops everyone connected, as when OpenRGB is closed and opened again.</summary>
    public void Drop() { lock (_clients) { foreach (var c in _clients) c.Dispose(); _clients.Clear(); } }
    public void Dispose() { _listener.Stop(); Drop(); }

    async Task Serve()
    {
        try
        {
            while (true)
            {
                var client = await _listener.AcceptTcpClientAsync();
                lock (_clients) _clients.Add(client);
                _ = Task.Run(() => { try { while (true) Answer(client.GetStream()); } catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException) { } });
            }
        }
        catch (Exception ex) when (ex is SocketException or ObjectDisposedException) { }
    }

    void Answer(NetworkStream s)
    {
        var (device, id, body) = OpenRgbClient.Read(s);
        void Reply(byte[] data) { var all = new byte[16 + data.Length]; OpenRgbClient.Header(all, device, id, data.Length); data.CopyTo(all, 16); s.Write(all); }
        switch (id)
        {
            case OpenRgbClient.Version: Reply(BitConverter.GetBytes(OpenRgbClient.Protocol)); break;
            case OpenRgbClient.Count: Reply(BitConverter.GetBytes(Keyboard ? 1 : 0)); break;
            case OpenRgbClient.Data: Reply(Describe()); break;
            case OpenRgbClient.UpdateLeds when !Refuse: 
                _colour = BitConverter.ToUInt32(body, 6);
                int light = (int)Math.Max(_colour & 0xFF, Math.Max(_colour >> 8 & 0xFF, _colour >> 16 & 0xFF));
                Painted++; Darkest = Math.Min(Darkest, light); Lightest = Math.Max(Lightest, light);
                break;
            case OpenRgbClient.UpdateMode when !Refuse:
                using (var r = new BinaryReader(new MemoryStream(body)))
                {
                    r.ReadUInt32();
                    int index = r.ReadInt32();
                    _modes[index] = OpenRgbClient.ReadMode(r);
                    Active = index;
                    Changes++;
                }
                break;
        }
    }

    byte[] Describe() => OpenRgbClient.Sized(w =>
    {
        w.Write(19);
        foreach (var t in new[] { "ASUS TUF Laptop Keyboard", "ASUS", "WMI Device", "", "", "pretend" }) OpenRgbClient.WriteText(w, t);
        w.Write((ushort)_modes.Length); w.Write(Active);
        foreach (var m in _modes) OpenRgbClient.WriteMode(w, m);
        w.Write((ushort)1);
        OpenRgbClient.WriteText(w, "Keyboard Backlight zone");
        w.Write(0); w.Write(1); w.Write(1); w.Write(1); w.Write((ushort)0); w.Write((ushort)0); w.Write(0);
        w.Write((ushort)1); OpenRgbClient.WriteText(w, "Keyboard Backlight LED"); w.Write(0);
        w.Write((ushort)1); w.Write(_colour);
        w.Write((ushort)0); w.Write(0);
    });
}
