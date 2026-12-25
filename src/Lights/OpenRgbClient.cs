using System.Buffers.Binary;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace HashBoard.Lights;

/// <summary>One effect a device offers, with everything OpenRGB wants back when it is chosen.</summary>
public sealed record OpenRgbMode(string Name, int Value, uint Flags, uint SpeedMin, uint SpeedMax, uint BrightnessMin, uint BrightnessMax,
    uint ColoursMin, uint ColoursMax, uint Speed, uint Brightness, uint Direction, uint ColourMode, uint[] Colours);

/// <summary>A device as OpenRGB describes it.</summary>
public sealed record OpenRgbController(int Index, string Name, int ActiveMode, IReadOnlyList<OpenRgbMode> Modes, uint[] Colours);

/// <summary>
/// A connection to OpenRGB's own server on this PC (its documented SDK protocol, version 5). Throws an IOException when
/// it stops answering.
/// </summary>
public sealed class OpenRgbClient : IDisposable
{
    public const uint Protocol = 5;
    public const uint Count = 0, Data = 1, Version = 40, ClientName = 50, UpdateLeds = 1050, UpdateMode = 1101;

    readonly TcpClient _tcp = new() { NoDelay = true };
    readonly NetworkStream _stream;

    public OpenRgbClient(int port)
    {
        try
        {
            _tcp.Connect(IPAddress.Loopback, port);
            _stream = _tcp.GetStream();
            _stream.ReadTimeout = _stream.WriteTimeout = 5000;
            uint theirs = BinaryPrimitives.ReadUInt32LittleEndian(Ask(0, Version, Bytes(w => w.Write(Protocol))));
            if (theirs < Protocol) throw new IOException($"this OpenRGB is too old (its protocol is {theirs})");
            Send(0, ClientName, "HashBoard\0"u8.ToArray());
        }
        catch (SocketException ex) { _tcp.Dispose(); throw new IOException(ex.Message, ex); }
        catch { _tcp.Dispose(); throw; }
    }

    public void Dispose() => _tcp.Dispose();

    public int DeviceCount() => (int)BinaryPrimitives.ReadUInt32LittleEndian(Ask(0, Count, Array.Empty<byte>()));

    public OpenRgbController Device(int index) => ReadController(index, Ask((uint)index, Data, Bytes(w => w.Write(Protocol))));

    public void SetColours(int device, uint[] colours) => Send((uint)device, UpdateLeds, Sized(w => { w.Write((ushort)colours.Length); foreach (var c in colours) w.Write(c); }));

    public void SetMode(int device, int index, OpenRgbMode mode) => Send((uint)device, UpdateMode, Sized(w => { w.Write(index); WriteMode(w, mode); }));

    // ------------------------------------------------------------------ packets

    void Send(uint device, uint id, byte[] data)
    {
        var all = new byte[16 + data.Length];
        Header(all, device, id, data.Length);
        data.CopyTo(all, 16);
        _stream.Write(all);
    }

    byte[] Ask(uint device, uint id, byte[] data)
    {
        Send(device, id, data);
        while (true)
        {
            // Other packets (the device list changed) can come in between.
            var (_, got, body) = Read(_stream);
            if (got == id) return body;
        }
    }

    internal static void Header(Span<byte> to, uint device, uint id, int size)
    {
        "ORGB"u8.CopyTo(to);
        BinaryPrimitives.WriteUInt32LittleEndian(to[4..], device);
        BinaryPrimitives.WriteUInt32LittleEndian(to[8..], id);
        BinaryPrimitives.WriteInt32LittleEndian(to[12..], size);
    }

    internal static (uint Device, uint Id, byte[] Body) Read(Stream from)
    {
        var head = new byte[16];
        from.ReadExactly(head);
        int size = BinaryPrimitives.ReadInt32LittleEndian(head.AsSpan(12));
        if (!head.AsSpan(0, 4).SequenceEqual("ORGB"u8) || size is < 0 or > 4_000_000) throw new IOException("that isn't OpenRGB answering");
        var body = new byte[size];
        from.ReadExactly(body);
        return (BinaryPrimitives.ReadUInt32LittleEndian(head.AsSpan(4)), BinaryPrimitives.ReadUInt32LittleEndian(head.AsSpan(8)), body);
    }

    internal static byte[] Bytes(Action<BinaryWriter> write)
    {
        using var m = new MemoryStream();
        using (var w = new BinaryWriter(m)) write(w);
        return m.ToArray();
    }

    /// <summary>Data that starts with its own whole size.</summary>
    internal static byte[] Sized(Action<BinaryWriter> write)
    {
        var data = Bytes(w => { w.Write(0); write(w); });
        BinaryPrimitives.WriteInt32LittleEndian(data, data.Length);
        return data;
    }

    internal static void WriteText(BinaryWriter w, string text)
    {
        var bytes = Encoding.UTF8.GetBytes(text + "\0");
        w.Write((ushort)bytes.Length);
        w.Write(bytes);
    }

    static string ReadText(BinaryReader r) => Encoding.UTF8.GetString(r.ReadBytes(r.ReadUInt16())).TrimEnd('\0');

    static uint[] ReadColours(BinaryReader r)
    {
        var colours = new uint[r.ReadUInt16()];
        for (int i = 0; i < colours.Length; i++) colours[i] = r.ReadUInt32();
        return colours;
    }

    internal static void WriteMode(BinaryWriter w, OpenRgbMode m)
    {
        WriteText(w, m.Name);
        w.Write(m.Value);
        foreach (var v in new[] { m.Flags, m.SpeedMin, m.SpeedMax, m.BrightnessMin, m.BrightnessMax, m.ColoursMin, m.ColoursMax, m.Speed, m.Brightness, m.Direction, m.ColourMode }) w.Write(v);
        w.Write((ushort)m.Colours.Length);
        foreach (var c in m.Colours) w.Write(c);
    }

    internal static OpenRgbMode ReadMode(BinaryReader r)
    {
        uint U() => r.ReadUInt32();
        return new(ReadText(r), r.ReadInt32(), U(), U(), U(), U(), U(), U(), U(), U(), U(), U(), U(), ReadColours(r));
    }

    static OpenRgbController ReadController(int index, byte[] data)
    {
        using var r = new BinaryReader(new MemoryStream(data));
        r.ReadUInt32();                                             // the size again
        r.ReadInt32();                                              // the kind of device
        var name = ReadText(r);
        for (int i = 0; i < 5; i++) ReadText(r);                    // maker, description, version, serial, location
        int modes = r.ReadUInt16(), active = r.ReadInt32();
        var list = new List<OpenRgbMode>();
        for (int i = 0; i < modes; i++) list.Add(ReadMode(r));
        for (int zones = r.ReadUInt16(); zones > 0; zones--)
        {
            ReadText(r);
            r.ReadBytes(16);                                        // kind, fewest, most and number of lights
            r.ReadBytes(r.ReadUInt16());                            // where they are
            for (int parts = r.ReadUInt16(); parts > 0; parts--) { ReadText(r); r.ReadBytes(12); }
            r.ReadUInt32();
        }
        for (int leds = r.ReadUInt16(); leds > 0; leds--) { ReadText(r); r.ReadUInt32(); }
        return new(index, name, active, list, ReadColours(r));
    }
}
