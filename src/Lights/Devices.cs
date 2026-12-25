namespace HashBoard.Lights;

public enum LightEffect { Steady, Breathe, Cycle, Strobe }
public enum LightSpeed { Slow, Normal, Fast }

/// <summary>What a light shows: a colour, an effect the device runs by itself, and that effect's speed (breathe and cycle only).</summary>
public sealed record LightLook(Rgb Colour, LightEffect Effect, LightSpeed Speed)
{
    public static bool HasSpeed(LightEffect e) => e is LightEffect.Breathe or LightEffect.Cycle;
}

/// <summary>What the lights should be doing: a brightness (0 = dark) and a look.</summary>
public sealed record LightTarget(int Level, LightLook Look);

/// <summary>
/// Something with lights. The page, the scenes and night mode only know this. Calls may take a moment: they are made off
/// the window's thread.
/// </summary>
public interface ILightDevice
{
    string Name { get; }
    /// <summary>Brightness steps above off.</summary>
    int Levels { get; }
    IReadOnlyList<LightEffect> Effects { get; }
    /// <summary>Null, or why it didn't take it.</summary>
    string? Show(LightTarget target);
}

/// <summary>The program that talks to the lights. It is started when something asks for its port.</summary>
public interface ILightEngine
{
    /// <summary>Whether it is on this PC.</summary>
    bool Here { get; }
    /// <summary>The port it answers on (on this PC only), starting it first if it isn't running; null when it can't.</summary>
    int? Port();
    /// <summary>Why it couldn't start, or "".</summary>
    string Problem { get; }
    /// <summary>Fetches it. Null, or why not.</summary>
    Task<string?> GetAsync();
}
