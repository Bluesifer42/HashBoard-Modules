namespace HashBoard.Lights;

public enum LightEffect { Steady, Breathe, Cycle, Strobe, Heartbeat, Candle, Blend, Drift }
public enum LightSpeed { Slow, Normal, Fast }
/// <summary>How far down an effect takes the light before it comes back up.</summary>
public enum LightFloor { Dark, Low, Medium, High }

/// <summary>
/// What a light shows: a colour, an effect and the effect's own settings. Steady and the colour cycle are the device's
/// own. The rest move, and are worked out here: a keyboard's built-in breathing always goes fully dark, these needn't.
/// </summary>
public sealed record LightLook(Rgb Colour, LightEffect Effect, LightSpeed Speed, LightFloor Floor = LightFloor.Low, Rgb Second = default)
{
    public static bool HasSpeed(LightEffect e) => e != LightEffect.Steady;
    public static bool HasFloor(LightEffect e) => e is LightEffect.Breathe or LightEffect.Strobe or LightEffect.Heartbeat or LightEffect.Candle;
    /// <summary>Worked out here, a colour at a time, and not by the device.</summary>
    public static bool Moves(LightEffect e) => e is not (LightEffect.Steady or LightEffect.Cycle);

    /// <summary>The colour it shows this many seconds after it started.</summary>
    public Rgb At(double seconds)
    {
        double Pick(double slow, double normal, double fast) => Speed switch { LightSpeed.Slow => slow, LightSpeed.Fast => fast, _ => normal };
        double Turn(double period) => seconds / period % 1;                       // how far round, 0 to 1
        static double Swing(double turn) => (1 + Math.Cos(turn * 2 * Math.PI)) / 2; // 1, down to 0, and back
        switch (Effect)
        {
            case LightEffect.Breathe: return Dim(Swing(Turn(Pick(8, 5, 2.5))));
            // Never more than two flashes a second: faster than three can harm people who are sensitive to it.
            case LightEffect.Strobe: return Dim(Turn(Pick(2, 1, 0.5)) < 0.5 ? 1 : 0);
            case LightEffect.Heartbeat:
            {
                double t = Turn(Pick(2, 1.4, 0.9));
                double Beat(double at) => Math.Exp(-Math.Pow((t - at) / 0.07, 2));
                return Dim(Math.Min(1, Beat(0.15) + 0.7 * Beat(0.42)));
            }
            case LightEffect.Candle:
            {
                // Waves that never line up again look like chance, and are the same every time they are checked.
                double t = seconds * Pick(0.6, 1, 1.7);
                return Dim(0.55 + 0.25 * Math.Sin(2.3 * t) + 0.15 * Math.Sin(5.9 * t + 1) + 0.05 * Math.Sin(13.7 * t + 2));
            }
            case LightEffect.Blend: return Second.Mix(Colour, Swing(Turn(Pick(16, 9, 4))));
            case LightEffect.Drift:
            {
                double side = Math.Sin(Turn(Pick(24, 14, 6)) * 2 * Math.PI);      // -1 to 1
                var (hue, strength, light) = Colour.Hue();
                // White has no neighbours on the wheel: it goes between warm and cool.
                if (strength < 0.15) return Colour.Mix(side > 0 ? new Rgb(255, 170, 90) : new Rgb(150, 190, 255), Math.Abs(side));
                return Rgb.FromHue((hue + 0.1 * side + 1) % 1, strength).Times(light);
            }
            default: return Colour;
        }
    }

    /// <summary>The colour between its lowest (0) and full (1). Squared, because eyes see half the light as much more than half as bright.</summary>
    Rgb Dim(double amount)
    {
        double low = Floor switch { LightFloor.Dark => 0, LightFloor.Low => 0.4, LightFloor.Medium => 0.6, _ => 0.8 };
        double seen = low + (1 - low) * Math.Clamp(amount, 0, 1);
        return Colour.Times(seen * seen);
    }
}
