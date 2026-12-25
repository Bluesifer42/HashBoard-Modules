namespace HashBoard.Lights;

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
    /// <summary>Shows a look, with the colour it has at this moment. Null, or why it didn't take it.</summary>
    string? Show(LightTarget target, Rgb now);
    /// <summary>Only the next colour of a look that moves, many times a second. Null, or why it couldn't be sent.</summary>
    string? Paint(Rgb now);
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
