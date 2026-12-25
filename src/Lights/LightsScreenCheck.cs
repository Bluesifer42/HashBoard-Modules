using System.Windows;
using HashBoard.Kit;

namespace HashBoard.Lights;

/// <summary>The Lights part of HashBoard's screen check, on a pretend OpenRGB and a pretend night mode: the real one is never started.</summary>
static class LightsScreenCheck
{
    public static void Run(ModuleCheck c, LightsModule m)
    {
        using var rgb = new PretendOpenRgb { Here = false };
        bool night = false;
        var engineWas = LightsModule.Engine;
        var nightWas = LightsModule.Night;
        LightsModule.Engine = () => rgb;
        LightsModule.Night = () => night;
        bool Shows(string effect, string colour, int level) => rgb.Effect == effect && rgb.Colour == colour && rgb.Level == level;
        try
        {
            var added = c.IsAdded(LightsInfo.Id) ? null : c.AddModule(LightsInfo.Id);
            c.Pump(m.FindAsync());
            c.Navigate(LightsInfo.Id); c.Pump(Task.Delay(300));
            var page = (LightsPage)c.Page(LightsInfo.Id)!;
            page.Refresh(); c.Pump(Task.Delay(100));
            c.Check("lights: the module adds, and offers to get OpenRGB first" + (added != null ? ": " + added : ""),
                added == null && c.NavShown(LightsInfo.Id) && page.GetCard.IsVisible && !page.Controls.IsVisible && page.StatusText.Text.Contains("isn't here yet"));
            c.Shot("60-lights-get");
            var early = c.Hb(new[] { "lights", "status" });
            c.Check("lights: hb lights says so too: " + early.Text, early.Text.Contains("OpenRGB"));

            var got = c.Hb(new[] { "lights", "get" });
            page.Refresh(); c.Pump(Task.Delay(200));
            c.Check("lights: with it here the keyboard is found, and nothing is changed until something is picked: " + got.Text,
                got.Code == 0 && m.Keeper != null && rgb.Changes == 0 && page.StatusText.Text.Contains("left as it is") && page.OnSwitch.IsChecked == false && !page.GetCard.IsVisible);
            c.Shot("61-lights-untouched");

            c.Pump(page.Pick(s => s.Colour = "#00FFFF"));
            c.Check("lights: picking a colour shows it at once", Shows("Static", "#00FFFF", 2));
            int before = rgb.Changes;
            c.Pump(page.Pick(s => s.Colour = "#00FFFF"));
            c.Check("lights: the same pick again changes nothing", rgb.Changes == before);
            page.DragTo(0.1, 0.2); page.DragTo(0.4, 0.1); page.DragTo(2.0 / 3, 0); page.SendDragged(); c.Pump(Task.Delay(400));
            c.Check("lights: dragging over the colours sends only where it ended", Shows("Static", "#0000FF", 2) && rgb.Changes == before + 1);
            c.Check("lights: keeping a scene needs a name, then keeps the look", page.KeepScene(" ") != null && page.KeepScene("Deep blue") == null && m.Settings.Scenes.Single().Colour == "#0000FF");

            var effect = c.Hb(new[] { "lights", "effect", "breathe", "slow" });
            c.Check("lights: hb lights effect sets the effect and its speed: " + effect.Text, effect.Code == 0 && rgb is { Effect: "Static", Level: 2 } && m.Settings is { Effect: LightEffect.Breathe, Speed: LightSpeed.Slow });
            page.Refresh();
            c.Check("lights: breathe offers a max and a min brightness; the second colour is only for two colours", page.LevelLabel.Text == "MAX BRIGHTNESS" && page.FloorRow.Visibility == Visibility.Visible && page.SecondRow.Visibility == Visibility.Collapsed && page.EffectChips.Children.Count == 8);
            var floor = c.Hb(new[] { "lights", "floor", "medium" });
            c.Hb(new[] { "lights", "effect", "breathe", "fast" });
            rgb.Watch(); c.Pump(Task.Delay(2700));
            c.Check($"lights: it breathes without going dark ({rgb.Darkest} to {rgb.Lightest}): {floor.Text}", floor.Code == 0 && rgb.Painted > 20 && rgb.Darkest is >= 92 and < 115 && rgb.Lightest > 240);
            var level = c.Hb(new[] { "lights", "level", "3" });
            c.Check("lights: hb lights level sets the brightness", level.Code == 0 && rgb is { Effect: "Static", Level: 3 });
            var bad = c.Hb(new[] { "lights", "colour", "beige-ish" });
            c.Check("lights: an unknown colour is refused and lists the names: " + bad.Text, bad.Code != 0 && bad.Text.Contains("warm white") && m.Settings.Colour == "#0000FF");
            page.Refresh(); c.Pump(Task.Delay(200));
            c.Shot("62-lights-on");
            var second = c.Hb(new[] { "lights", "second", "pink" });
            page.Refresh(); c.Pump(Task.Delay(200));
            c.Check("lights: a second colour starts two colours, and the page offers both: " + second.Text, second.Code == 0 && m.Settings is { Effect: LightEffect.Blend, Second: "#FF3282" } && page.SecondRow.IsVisible && page.LevelLabel.Text == "BRIGHTNESS" && page.FloorRow.Visibility == Visibility.Collapsed);
            c.Shot("62b-lights-two");
            c.Hb(new[] { "lights", "effect", "breathe", "slow" });

            night = true; m.CheckNight(); c.Pump(Task.Delay(400));
            c.Check("lights: night mode makes them dark: " + m.StatusText(), rgb.Level == 0 && m.Dark && m.StatusText().Contains("night mode"));
            rgb.Watch(); c.Pump(Task.Delay(300));
            c.Check("lights: and nothing moves in the dark", rgb.Painted == 0);
            var atNight = rgb.Changes;
            var pick = c.Hb(new[] { "lights", "colour", "red" });
            c.Check("lights: a colour picked in night mode waits, and stays dark", pick.Code == 0 && rgb.Level == 0 && rgb.Changes == atNight);
            night = false; m.CheckNight(); c.Pump(Task.Delay(400));
            c.Check("lights: they come back after, with the colour picked meanwhile", rgb is { Effect: "Static", Level: 3 } && m.Settings.Colour == "#FF0000" && rgb.Colour.EndsWith("0000") && rgb.Colour != "#000000");

            var scene = c.Hb(new[] { "lights", "scene", "deep blue" });
            c.Check("lights: a scene brings its whole look back", scene.Code == 0 && Shows("Static", "#0000FF", 2));
            rgb.Drop();
            var after = c.Hb(new[] { "lights", "colour", "green" });
            c.Check("lights: if OpenRGB was closed meanwhile, the next change finds it again: " + after.Text, after.Code == 0 && Shows("Static", "#00FF00", 2));
            var off = c.Hb(new[] { "lights", "off" });
            c.Check("lights: hb lights off turns them off, and the settings are kept", off.Code == 0 && rgb.Level == 0 && LightsSettings.Load() is { On: false, Chosen: true, Scenes.Count: 1 });
            rgb.Refuse = true;
            var refused = c.Hb(new[] { "lights", "on" });
            c.Check("lights: a keyboard that won't take it is said, not hidden: " + refused.Text, refused.Code != 0 && refused.Text.Contains("didn't take"));
            rgb.Refuse = false;
            var again = c.Hb(new[] { "lights", "on" });
            c.Check("lights: and the next try sends it again", again.Code == 0 && rgb.Level == 2);

            var guide = (LightsGuide)((IModuleSetup)m).SetupGuides().Single();
            c.Pump(guide.RefreshAsync());
            c.Check("lights setup: OpenRGB and the keyboard", guide.Checks() is { Count: 2 } g && g.All(x => x.State == CheckState.Ok) && g[1].Title.Contains("keyboard"));
            var w = c.OpenSetupPretend(guide); c.Pump(Task.Delay(300));
            if (w.Content is FrameworkElement fe) c.ShotOf(fe, "63-lights-setup");
            w.Close();
        }
        finally { LightsModule.Engine = engineWas; LightsModule.Night = nightWas; }
    }
}
