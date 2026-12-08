using Uix.Daemon.Recorder;

namespace Uix.Daemon.Tests;

/// <summary>S29b review: the recorder prefers the generator's web alternative by its parsed target tech, never by text.</summary>
public sealed class RecorderWebSelectorTests
{
    [Theory]
    [InlineData("window[name=\"Edge\"] >> cdp::button[attr.data-testid=\"save\"]", true)]
    [InlineData("window[name=\"Edge\"] >> web::button[attr.data-testid=\"save\"]", true)]
    [InlineData("window[name=\"Edge\"] >> WEB::button", true)]
    [InlineData("window[name=\"Edge\"] >> button[name=\"Speichern\"]", false)]
    [InlineData("window[name=\"Edge\"] >> button[name=\"copy web::button here\"]", false)]
    [InlineData("window[name=\"cdp::x\"] >> edit", false)]
    [InlineData("window >> msaa::client", false)]
    [InlineData("not [ a selector", false)]
    public void Only_a_target_segment_of_cdp_or_web_counts(string selector, bool expected) =>
        Assert.Equal(expected, RecorderService.IsWebSelector(selector));
}
