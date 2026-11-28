using Uix.Core.Selectors.Generation;

namespace Uix.Core.Tests;

public class ValueStabilityTests
{
    [Theory]
    [InlineData("3f2504e0-4f89-11d3-9a0c-0305e82c3301", "GUID")]
    [InlineData("{3F2504E0-4F89-11D3-9A0C-0305E82C3301}", "GUID")]
    [InlineData("3f2504e04f8911d39a0c0305e82c3301", "GUID")]
    [InlineData("15", "numeric")]
    [InlineData("4711", "numeric")]
    [InlineData("-3", "numeric")]
    [InlineData("1.5", "numeric")]
    [InlineData("Button_3f9a2c7d", "hash")]
    [InlineData("WindowsForms10.Window.8.app.0.141b42a_r6_ad1", "hash")]
    [InlineData("item_20261128", "numeric run")]
    [InlineData("row_123456", "numeric run")]
    [InlineData("aZ3kQ9xLmP2vR7tY", "random token")]
    [InlineData("", "empty")]
    [InlineData("   ", "empty")]
    public void Generated_values_are_volatile(string value, string reason) => Assert.Equal(reason, ValueStability.VolatileReason(value));

    [Theory]
    [InlineData("ClickTargetButton")]
    [InlineData("NewsletterCheckBox")]
    [InlineData("ItemsListBox")]
    [InlineData("ClickCounterText")]
    [InlineData("num7Button")]
    [InlineData("CalculatorResults")]
    [InlineData("MainWindow")]
    [InlineData("Minimize-Restore")]
    [InlineData("Windows.UI.Core.CoreWindow")]
    [InlineData("ApplicationFrameWindow")]
    [InlineData("Chrome_WidgetWin_1")]
    [InlineData("CabinetWClass")]
    [InlineData("#32770")]
    [InlineData("Rechnung 1001")]
    [InlineData("Zeile 001")]
    [InlineData("Facade")]
    [InlineData("OK")]
    [InlineData("Ümlaut-Eintrag äöü ß")]
    [InlineData("Item2Of3")]
    [InlineData("D3D11Device")]
    [InlineData("Feb2026")]
    [InlineData("Cafe2024")]
    [InlineData("abc123")]
    [InlineData("Row1Col2Cell3")]
    [InlineData("ListViewItem-0")] // index-based: generic rule says stable, the UIA profile flags it for aid
    public void Readable_identifiers_are_stable(string value) => Assert.Null(ValueStability.VolatileReason(value));
}
