using System.IO;

namespace HashBoard.Lights;

/// <summary>A device OpenRGB found. One colour for all of it; effects that move are its steady colour, changed as they go.</summary>
public sealed class OpenRgbLight : ILightDevice, IDisposable
{
    static readonly string[] SteadyNames = { "Static" }, CycleNames = { "Color Cycle", "Spectrum Cycle" };
    /// <summary>In the order they are offered.</summary>
    static readonly LightEffect[] Known =
    {
        LightEffect.Steady, LightEffect.Breathe, LightEffect.Heartbeat, LightEffect.Candle, LightEffect.Blend, LightEffect.Drift, LightEffect.Cycle, LightEffect.Strobe,
    };

    readonly ILightEngine _engine;
    readonly string _name;
    OpenRgbClient? _client;
    OpenRgbController _device;

    OpenRgbLight(ILightEngine engine, OpenRgbClient client, OpenRgbController device)
    {
        _engine = engine;
        _client = client;
        _device = device;
        _name = device.Name;
        Effects = Known.Where(e => ModeOf(e) >= 0).ToArray();
    }

    /// <summary>The first light OpenRGB has found, or null. Only reads. It may still be looking when it starts: that is waited for.</summary>
    public static OpenRgbLight? Find(ILightEngine engine, TimeSpan wait)
    {
        if (engine.Port() is not int port) return null;
        var client = new OpenRgbClient(port);
        try
        {
            var until = DateTime.UtcNow + wait;
            int count;
            while ((count = client.DeviceCount()) == 0 && DateTime.UtcNow < until) Thread.Sleep(250);
            for (int i = 0; i < count; i++)
            {
                var light = new OpenRgbLight(engine, client, client.Device(i));
                if (light.Effects.Contains(LightEffect.Steady)) return light;
            }
        }
        catch { client.Dispose(); throw; }
        client.Dispose();
        return null;
    }

    public string Name => _name == "ASUS TUF Laptop Keyboard" ? "Laptop keyboard" : _name;
    public int Levels => 3;
    public IReadOnlyList<LightEffect> Effects { get; }
    public void Dispose() => _client?.Dispose();

    int ModeOf(LightEffect effect)
    {
        var names = effect == LightEffect.Cycle ? CycleNames : SteadyNames;
        for (int i = 0; i < _device.Modes.Count; i++) if (names.Contains(_device.Modes[i].Name)) return i;
        return -1;
    }

    /// <summary>A step out of a number of steps, between a device's own lowest and highest value.</summary>
    static uint Between(uint min, uint max, int step, int steps) => (uint)(min + ((long)max - min) * step / steps);

    /// <summary>OpenRGB's way of writing a colour: red lowest.</summary>
    public static uint Pack(Rgb c) => c.R | (uint)c.G << 8 | (uint)c.B << 16;

    public string? Show(LightTarget target, Rgb now)
    {
        for (int attempt = 0; ; attempt++)
        {
            try { return Send(target, now); }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException)
            {
                // It was closed or stopped: the next try starts it again.
                _client?.Dispose();
                _client = null;
                if (attempt > 0) return "OpenRGB stopped answering: " + ex.Message;
            }
        }
    }

    public string? Paint(Rgb now)
    {
        if (_client == null) return "OpenRGB isn't running.";
        // Only the colour: the brightness stays where it is, so the keyboard's own brightness keys still work.
        try { _client.SetColours(_device.Index, Enumerable.Repeat(Pack(now), _device.Colours.Length).ToArray()); return null; }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException)
        {
            _client.Dispose();
            _client = null;
            return "OpenRGB stopped answering: " + ex.Message;
        }
    }

    string? Send(LightTarget target, Rgb shade)
    {
        if (_client == null)
        {
            if (_engine.Port() is not int port) return _engine.Problem.Length > 0 ? _engine.Problem : "OpenRGB isn't running.";
            _client = new OpenRgbClient(port);
            var until = DateTime.UtcNow.AddSeconds(5);
            while (true)
            {
                int count = _client.DeviceCount();
                var again = Enumerable.Range(0, count).Select(_client.Device).FirstOrDefault(d => d.Name == _name);
                if (again != null) { _device = again; break; }
                if (DateTime.UtcNow > until) return "OpenRGB doesn't see these lights any more.";
                Thread.Sleep(250);
            }
        }
        int index = ModeOf(target.Look.Effect);
        if (index < 0) return "These lights don't have that effect.";
        var mode = _device.Modes[index] with { };
        mode = mode with
        {
            Brightness = Between(mode.BrightnessMin, mode.BrightnessMax, Math.Clamp(target.Level, 0, Levels), Levels),
            Speed = target.Look.Effect == LightEffect.Cycle ? Between(mode.SpeedMin, mode.SpeedMax, (int)target.Look.Speed, 2) : mode.Speed,
        };
        uint colour = Pack(shade);
        // The colour first: choosing the effect then sends both to the lights together.
        _client.SetColours(_device.Index, Enumerable.Repeat(colour, _device.Colours.Length).ToArray());
        _client.SetMode(_device.Index, index, mode);
        var now = _client.Device(_device.Index);
        // It hands changes to the lights on a thread of its own, and one that comes while it is busy with the last can be lost.
        Thread.Sleep(40);
        bool took = now.ActiveMode == index && now.Modes[index].Brightness == mode.Brightness && now.Modes[index].Speed == mode.Speed && now.Colours.All(c => c == colour);
        return took ? null : "The lights didn't take that.";
    }
}
