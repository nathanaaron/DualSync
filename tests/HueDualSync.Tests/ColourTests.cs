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
