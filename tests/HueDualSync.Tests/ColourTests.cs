using HueDualSync.Core;
using Xunit;

namespace HueDualSync.Tests;

public class ColourTests
{
    private static float[] Rgb(float r, float g, float b) => [r, g, b];
    private static float Luma(float[] c) => 0.2126f * c[0] + 0.7152f * c[1] + 0.0722f * c[2];
    private static float Spread(float[] c) => c.Max() - c.Min();

    [Fact]
    public void Defaults_leave_colour_unchanged()
    {
        var c = Rgb(0.7f, 0.4f, 0.2f);
        ScreenMapping.ApplySaturation(c, new SaturationTuning(1, 1, 1, 1));
        Assert.Equal([0.7f, 0.4f, 0.2f], c);
    }

    [Fact]
    public void Zero_overall_gives_grey_with_same_luminance()
    {
        var c = Rgb(0.7f, 0.4f, 0.2f);
        float before = Luma(c);
        ScreenMapping.ApplySaturation(c, new SaturationTuning(0, 1, 1, 1));
        Assert.Equal(c[0], c[1], 4);
        Assert.Equal(c[1], c[2], 4);
        Assert.Equal(before, Luma(c), 3);
    }

    [Fact]
    public void Higher_saturation_increases_spread_and_clamps()
    {
        var c = Rgb(0.6f, 0.45f, 0.4f);
        float before = Spread(c);
        ScreenMapping.ApplySaturation(c, new SaturationTuning(3, 1, 1, 1));
        Assert.True(Spread(c) > before);
        Assert.All(c, v => Assert.InRange(v, 0f, 1f));
    }

    [Theory]
    [InlineData(1f, 0f, 0f, 2f)]       // pure red   -> red factor
    [InlineData(0f, 1f, 0f, 0.5f)]     // pure green -> green factor
    [InlineData(0f, 0f, 1f, 1.5f)]     // pure blue  -> blue factor
    [InlineData(1f, 1f, 0f, 1.25f)]    // yellow (60°)   -> halfway red/green
    [InlineData(0f, 1f, 1f, 1.0f)]     // cyan (180°)    -> halfway green/blue
    [InlineData(1f, 0f, 1f, 1.75f)]    // magenta (300°) -> halfway blue/red
    public void Per_colour_factor_blends_by_hue(float r, float g, float b, float expected)
    {
        var t = new SaturationTuning(1, 2f, 0.5f, 1.5f);
        Assert.Equal(expected, ScreenMapping.SaturationFactor(Rgb(r, g, b), t), 3);
    }

    [Fact]
    public void Per_colour_factor_multiplies_overall()
    {
        var t = new SaturationTuning(2f, 1f, 1.5f, 1f);
        Assert.Equal(3f, ScreenMapping.SaturationFactor(Rgb(0, 1, 0), t), 3);
    }

    [Fact]
    public void Grey_ignores_per_colour_settings()
    {
        var t = new SaturationTuning(1.5f, 2f, 0f, 2f);
        var c = Rgb(0.5f, 0.5f, 0.5f);
        ScreenMapping.ApplySaturation(c, t);
        Assert.Equal([0.5f, 0.5f, 0.5f], c);
    }

    [Fact]
    public void Old_settings_files_get_neutral_per_colour_values()
    {
        var b = System.Text.Json.JsonSerializer.Deserialize<BridgeSettings>("""{"Name":"x","Saturation":140}""")!;
        var t = SaturationTuning.From(b);
        Assert.Equal(new SaturationTuning(1.4f, 1f, 1f, 1f), t);
    }

    [Fact]
    public void Settings_are_clamped_to_their_ranges()
    {
        var t = SaturationTuning.From(new BridgeSettings { Saturation = 999, SaturationRed = -5, SaturationGreen = 500, SaturationBlue = 100 });
        Assert.Equal(new SaturationTuning(3f, 0f, 2f, 1f), t);
    }
}

public class WhiteBalanceTests
{
    [Fact]
    public void Gains_scale_each_channel_and_clamp()
    {
        float[] c = [0.8f, 0.5f, 0.9f];
        ScreenMapping.ApplyWhiteBalance(c, new WhiteBalance(1.5f, 0.5f, 1f));
        Assert.Equal(1f, c[0], 4);      // 1.2 clamped
        Assert.Equal(0.25f, c[1], 4);
        Assert.Equal(0.9f, c[2], 4);
    }

    [Fact]
    public void White_preview_sends_white_through_white_balance_and_brightness()
    {
        float[] picture = [0.2f, 0.7f, 0.1f], output = new float[3];
        ScreenMapping.ComposeOutput(picture, output, new SaturationTuning(3, 2, 2, 2), new WhiteBalance(1f, 0.9f, 0.6f), 0.5f, showWhite: true);
        Assert.Equal([0.5f, 0.45f, 0.3f], output);   // saturation is ignored for white
    }

    [Fact]
    public void Normal_output_applies_saturation_then_white_balance_then_brightness()
    {
        float[] picture = [0.6f, 0.4f, 0.4f], expected = [0.6f, 0.4f, 0.4f], output = new float[3];
        var sat = new SaturationTuning(1.5f, 1, 1, 1);
        var wb = new WhiteBalance(0.8f, 1f, 1.2f);
        ScreenMapping.ApplySaturation(expected, sat);
        ScreenMapping.ApplyWhiteBalance(expected, wb);
        for (int i = 0; i < 3; i++) expected[i] *= 0.7f;
        ScreenMapping.ComposeOutput(picture, output, sat, wb, 0.7f, showWhite: false);
        for (int i = 0; i < 3; i++) Assert.Equal(expected[i], output[i], 5);
    }

    [Fact]
    public void Defaults_and_ranges()
    {
        var old = System.Text.Json.JsonSerializer.Deserialize<BridgeSettings>("""{"Name":"x"}""")!;
        Assert.Equal(new WhiteBalance(1f, 1f, 1f), WhiteBalance.From(old));
        Assert.Equal(new WhiteBalance(0.5f, 1.5f, 1f), WhiteBalance.From(new BridgeSettings { WhiteRed = 0, WhiteGreen = 999, WhiteBlue = 100 }));
    }

    [Fact]
    public void White_preview_is_never_saved()
    {
        var json = System.Text.Json.JsonSerializer.Serialize(new BridgeSettings { WhitePreview = true });
        Assert.DoesNotContain("WhitePreview", json);
    }
}

public class PerLightAdjustTests
{
    [Fact]
    public void Light_values_stack_on_the_bridge_values()
    {
        var b = new BridgeSettings { Saturation = 200, SaturationRed = 50, WhiteRed = 80, WhiteBlue = 120 };
        b.SetAdjust("lamp", LightAdjust.Neutral with { Saturation = 50, SaturationRed = 200, WhiteRed = 50, WhiteBlue = 150 });
        var sat = SaturationTuning.From(b, "lamp");
        Assert.Equal(1.0f, sat.Overall, 4);   // 200 % × 50 %
        Assert.Equal(1.0f, sat.Red, 4);
        var wb = WhiteBalance.From(b, "lamp");
        Assert.Equal(0.4f / 1.8f, wb.Red / wb.Blue, 3);   // 0.8×0.5 vs 1.2×1.5
        Assert.Equal(SaturationTuning.From(b), SaturationTuning.From(b, "other"));   // lights without their own use the bridge's
        Assert.Equal(WhiteBalance.From(b), WhiteBalance.From(b, "other"));
    }

    [Fact]
    public void Temperature_and_tint_add_between_bridge_and_light()
    {
        var b = new BridgeSettings { Temperature = 30, Tint = -10 };
        b.SetAdjust("lamp", LightAdjust.Neutral with { Temperature = 20, Tint = 10 });
        var both = WhiteBalance.From(b, "lamp");
        var direct = new BridgeSettings { Temperature = 50 };
        Assert.Equal(WhiteBalance.From(direct), both);
    }

    [Fact]
    public void Neutral_temperature_and_tint_change_nothing()
    {
        var (r, g, bl) = ColourTemperature.Gains(0, 0);
        Assert.Equal(1f, r, 4); Assert.Equal(1f, g, 4); Assert.Equal(1f, bl, 4);
        Assert.Equal(new WhiteBalance(1, 1, 1), WhiteBalance.From(new BridgeSettings()));
    }

    [Fact]
    public void Warmer_lowers_blue_cooler_lowers_red_and_never_brightens()
    {
        var warm = ColourTemperature.Gains(100, 0);
        Assert.Equal(1f, warm.R, 4);
        Assert.True(warm.G < 1 && warm.B < warm.G, $"{warm}");
        var cool = ColourTemperature.Gains(-100, 0);
        Assert.Equal(1f, cool.B, 4);
        Assert.True(cool.R < cool.G && cool.G < 1, $"{cool}");
        Assert.InRange(ColourTemperature.Kelvin(100), 2699, 2701);
        Assert.InRange(ColourTemperature.Kelvin(-100), 11990, 12010);
        Assert.InRange(ColourTemperature.Kelvin(0), 6499, 6501);
        Assert.True(ColourTemperature.Kelvin(50) is > 2700 and < 6500);
    }

    [Fact]
    public void Tint_moves_between_green_and_magenta()
    {
        var magenta = ColourTemperature.Gains(0, 100);
        Assert.True(magenta.G < 1 && magenta.R == 1 && magenta.B == 1);
        var green = ColourTemperature.Gains(0, -100);
        Assert.True(green.G == 1 && green.R < 1 && green.B < 1);
    }

    [Fact]
    public void Setting_neutral_removes_the_light_and_replaces_the_dictionary()
    {
        var b = new BridgeSettings();
        b.SetAdjust("lamp", LightAdjust.Neutral with { Tint = 5 });
        var before = b.Lights;
        b.SetAdjust("lamp", LightAdjust.Neutral);
        Assert.Empty(b.Lights);
        Assert.NotSame(before, b.Lights);   // never mutated in place (read by the sender thread)
        Assert.Single(before);
    }

    [Fact]
    public void Bridge_values_map_to_the_existing_fields()
    {
        var b = new BridgeSettings();
        b.SetAdjust(null, LightAdjust.Neutral with { Saturation = 200, Temperature = 15, WhiteGreen = 90 });
        Assert.Equal((200, 15, 90), (b.Saturation, b.Temperature, b.WhiteGreen));
        Assert.Equal(200, b.GetAdjust(null).Saturation);
        Assert.Empty(b.Lights);
    }

    [Fact]
    public void Per_light_values_survive_saving_and_old_files_load()
    {
        var b = new BridgeSettings();
        b.SetAdjust("efb556b6", LightAdjust.Neutral with { Saturation = 120, Temperature = -20, WhiteBlue = 110 });
        var json = System.Text.Json.JsonSerializer.Serialize(b);
        var back = System.Text.Json.JsonSerializer.Deserialize<BridgeSettings>(json)!;
        Assert.Equal(b.GetAdjust("efb556b6"), back.GetAdjust("efb556b6"));
        Assert.Equal(LightAdjust.Neutral, back.GetAdjust("missing"));

        var old = System.Text.Json.JsonSerializer.Deserialize<BridgeSettings>("""{"Name":"x","Saturation":200,"WhiteRed":90}""")!;
        Assert.Empty(old.Lights);
        Assert.Equal((200, 0, 0), (old.Saturation, old.Temperature, old.Tint));
    }
}

public class IdentifyTests
{
    [Fact]
    public void Flash_blinks_white_and_off_then_stops()
    {
        Span<float> rgb = stackalloc float[3];
        ScreenMapping.IdentifyFlash(rgb, 0); Assert.Equal(1f, rgb[0]);
        ScreenMapping.IdentifyFlash(rgb, 450); Assert.Equal(0f, rgb[1]);
        ScreenMapping.IdentifyFlash(rgb, 650); Assert.Equal(1f, rgb[2]);
        ScreenMapping.IdentifyFlash(rgb, ScreenMapping.IdentifyMs + 1); Assert.Equal(0f, rgb[0]);
    }

    [Fact]
    public void Identify_is_never_saved()
    {
        var b = new BridgeSettings { Identify = new IdentifyRequest("lamp", 1) };
        Assert.DoesNotContain("Identify", System.Text.Json.JsonSerializer.Serialize(b));
    }
}

public class MasterBrightnessAndDisplayTests
{
    [Fact]
    public void Master_brightness_multiplies_the_bridge_brightness()
    {
        Assert.Equal(0.4f, ScreenMapping.CombinedBrightness(50, 80), 4);
        Assert.Equal(1f, ScreenMapping.CombinedBrightness(100, 100), 4);
        Assert.Equal(1f, ScreenMapping.CombinedBrightness(150, 120), 4);   // clamped
        Assert.Equal(0f, ScreenMapping.CombinedBrightness(0, 100), 4);
    }

    [Fact]
    public void Only_real_display_changes_count()
    {
        var t = new DisplayStateTracker();
        Assert.Equal(DisplayChange.None, t.Update(DisplayState.On));          // state at app start
        Assert.Equal(DisplayChange.None, t.Update(DisplayState.Dimmed));
        Assert.Equal(DisplayChange.None, t.Update(DisplayState.On));          // dimmed → on is not "turned on"
        Assert.Equal(DisplayChange.TurnedOff, t.Update(DisplayState.Off));
        Assert.Equal(DisplayChange.None, t.Update(DisplayState.Off));         // repeats ignored
        Assert.Equal(DisplayChange.TurnedOn, t.Update(DisplayState.On));
        t.Update(DisplayState.Dimmed);
        Assert.Equal(DisplayChange.TurnedOff, t.Update(DisplayState.Off));
    }

    [Fact]
    public void Display_on_turns_lights_on_or_starts_sync()
    {
        var o = new AppSettings { LightsOnWhenDisplayOn = true };
        Assert.Equal(new DisplayPlan(false, false, true), DisplayPlan.For(DisplayChange.TurnedOn, o, syncing: false));
        Assert.Equal(default, DisplayPlan.For(DisplayChange.TurnedOn, o, syncing: true));    // already on
        o.StartWhenDisplayOn = true;
        Assert.Equal(new DisplayPlan(true, false, null), DisplayPlan.For(DisplayChange.TurnedOn, o, syncing: false));   // sync turns them on
        Assert.Equal(default, DisplayPlan.For(DisplayChange.TurnedOn, new AppSettings(), syncing: false));
    }

    [Fact]
    public void Display_off_stops_sync_before_turning_lights_off()
    {
        var o = new AppSettings { LightsOffWhenDisplayOff = true };
        Assert.Equal(new DisplayPlan(false, true, false), DisplayPlan.For(DisplayChange.TurnedOff, o, syncing: true));
        Assert.Equal(new DisplayPlan(false, false, false), DisplayPlan.For(DisplayChange.TurnedOff, o, syncing: false));
        var stopOnly = new AppSettings { StopWhenDisplayOff = true };
        Assert.Equal(new DisplayPlan(false, true, null), DisplayPlan.For(DisplayChange.TurnedOff, stopOnly, syncing: true));
        Assert.Equal(default, DisplayPlan.For(DisplayChange.TurnedOff, new AppSettings(), syncing: true));
    }
}

public class IdleBrightnessTests
{
    [Fact]
    public void Sliders_map_to_hue_brightness()
    {
        Assert.Equal(254, LightPower.HueBrightness(100, new BridgeSettings { Brightness = 100 }));
        Assert.Equal(127, LightPower.HueBrightness(50, new BridgeSettings { Brightness = 100 }));
        Assert.Equal(64, LightPower.HueBrightness(50, new BridgeSettings { Brightness = 50 }));
        Assert.Equal(1, LightPower.HueBrightness(0, new BridgeSettings { Brightness = 100 }));   // dimmest, not off
    }
}

public class TemporaryErrorTests
{
    [Fact]
    public void Restarting_or_unreachable_bridges_are_retried_but_wrong_certificates_are_not()
    {
        Assert.True(BridgeSession.IsTemporary(new BridgeBusyException(500)));
        Assert.True(BridgeSession.IsTemporary(new TaskCanceledException()));
        Assert.True(BridgeSession.IsTemporary(new HttpRequestException("refused", new System.Net.Sockets.SocketException(10061))));
        Assert.False(BridgeSession.IsTemporary(new HttpRequestException("cert", new System.Security.Authentication.AuthenticationException())));
        Assert.False(BridgeSession.IsTemporary(new InvalidOperationException("Choose an entertainment area for this bridge")));
    }
}

public class TvPowerTests
{
    [Fact]
    public void Reads_each_brands_power_status()
    {
        Assert.Equal(DisplayState.On, TvPower.ParseSony("""{"result":[{"status":"active"}],"id":50}"""));
        Assert.Equal(DisplayState.Off, TvPower.ParseSony("""{"result":[{"status":"standby"}],"id":50}"""));
        Assert.Null(TvPower.ParseSony("""{"error":[403,"Forbidden"],"id":50}"""));
        Assert.Null(TvPower.ParseSony("<html>"));
        Assert.Equal(DisplayState.Off, TvPower.ParseSamsung("""{"device":{"PowerState":"standby","name":"[TV] Samsung"}}"""));
        Assert.Equal(DisplayState.On, TvPower.ParseSamsung("""{"device":{"PowerState":"on"}}"""));
        Assert.Equal(DisplayState.On, TvPower.ParseSamsung("""{"device":{"name":"[TV] 2016"}}"""));   // older sets: answering = on
        Assert.Equal(DisplayState.On, TvPower.ParseRoku("<device-info><power-mode>PowerOn</power-mode></device-info>"));
        Assert.Equal(DisplayState.Off, TvPower.ParseRoku("<device-info><power-mode>DisplayOff</power-mode></device-info>"));
        Assert.Equal(DisplayState.Off, TvPower.ParsePhilips("""{"powerstate":"Standby"}"""));
        Assert.Equal(DisplayState.On, TvPower.ParsePhilips("""{"powerstate":"On"}"""));
    }

    [Fact]
    public void Standby_and_coming_on_are_display_changes_but_the_first_answer_is_not()
    {
        var t = new TvPowerTracker();
        Assert.Equal(DisplayChange.None, t.Update(DisplayState.On));        // app started with the TV on
        Assert.Equal(DisplayChange.TurnedOff, t.Update(DisplayState.Off));  // remote: standby
        Assert.Equal(DisplayChange.None, t.Update(DisplayState.Off));
        Assert.Equal(DisplayChange.TurnedOn, t.Update(DisplayState.On));
    }

    [Fact]
    public void A_tv_that_stops_answering_counts_as_off_only_after_several_polls()
    {
        var t = new TvPowerTracker();
        Assert.Equal(DisplayChange.None, t.Update(null));   // never answered: unknown, never "off"
        t.Update(DisplayState.On);
        for (int i = 1; i < TvPowerTracker.MissesForOff; i++) Assert.Equal(DisplayChange.None, t.Update(null));   // a hiccup
        Assert.Equal(DisplayChange.None, t.Update(DisplayState.On));
        for (int i = 1; i < TvPowerTracker.MissesForOff; i++) t.Update(null);
        Assert.Equal(DisplayChange.TurnedOff, t.Update(null));
        Assert.Equal(DisplayChange.None, t.Update(null));
        Assert.Equal(DisplayChange.TurnedOn, t.Update(DisplayState.On));
    }

    [Fact]
    public void Windows_waking_the_display_is_ignored_while_the_tv_is_off()
    {
        Assert.False(DisplaySources.Accept(DisplaySource.Windows, DisplayChange.TurnedOn, DisplayState.Off));
        Assert.True(DisplaySources.Accept(DisplaySource.Windows, DisplayChange.TurnedOn, DisplayState.On));
        Assert.True(DisplaySources.Accept(DisplaySource.Windows, DisplayChange.TurnedOn, null));   // not following a TV
        Assert.True(DisplaySources.Accept(DisplaySource.Windows, DisplayChange.TurnedOff, DisplayState.Off));
        Assert.True(DisplaySources.Accept(DisplaySource.Tv, DisplayChange.TurnedOn, DisplayState.On));
    }
}
