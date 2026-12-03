using Uix.Core.Actions;

namespace Uix.Core.Tests.Actions;

/// <summary>Grammar of <c>action.sendKeys</c> (SPEC-PHASE4 §5.4).</summary>
public class KeyChordParserTests
{
    private static KeySequence Ok(string text)
    {
        var result = KeyChordParser.Parse(text);
        Assert.True(result.Ok, result.Error?.Message);
        return result.Sequence!;
    }

    private static KeySyntaxError Error(string text)
    {
        var result = KeyChordParser.Parse(text);
        Assert.False(result.Ok, $"'{text}' parsed as {result.Sequence}");
        return result.Error!;
    }

    [Theory]
    [InlineData("Enter", "Enter")]
    [InlineData("ctrl+s", "Ctrl+S")]
    [InlineData("Control+Shift+s", "Ctrl+Shift+S")]
    [InlineData("shift+ctrl+S", "Ctrl+Shift+S")]
    [InlineData("Tab*3", "Tab*3")]
    [InlineData("  Ctrl+A   Delete ", "Ctrl+A Delete")]
    [InlineData("Esc Del Ins", "Escape Delete Insert")]
    [InlineData("F1 F24 Apps Plus Minus Comma Period", "F1 F24 Apps Plus Minus Comma Period")]
    [InlineData("Alt+F4", "Alt+F4")]
    [InlineData("Shift+Tab*2 7 z", "Shift+Tab*2 7 Z")]
    [InlineData("PageUp pagedown HOME end up Down LEFT right space backspace", "PageUp PageDown Home End Up Down Left Right Space Backspace")]
    public void Parses_to_the_canonical_form(string text, string canonical) => Assert.Equal(canonical, Ok(text).ToString());

    [Fact]
    public void Chords_carry_modifiers_key_and_count()
    {
        var chord = Assert.Single(Ok("Ctrl+Alt+Delete").Chords);
        Assert.Equal(KeyModifiers.Ctrl | KeyModifiers.Alt, chord.Modifiers);
        Assert.Equal("Delete", chord.Key);
        Assert.Equal(1, chord.Count);
        Assert.Equal(50, Ok("Down*50").Chords[0].Count);
    }

    [Theory]
    [InlineData("Win+R", 0, 3)]
    [InlineData("Ctrl+LWin", 5, 9)]
    [InlineData("RWin", 0, 4)]
    [InlineData("Meta+L", 0, 4)]
    public void The_windows_key_is_a_syntax_error_with_a_hint(string text, int start, int end)
    {
        var error = Error(text);
        Assert.Equal((start, end), (error.Start, error.End));
        Assert.Contains("Windows key is never sent", error.Message);
    }

    [Theory]
    [InlineData("", 0)]
    [InlineData("   ", 0)]
    [InlineData("Ctrl", 0)]
    [InlineData("Ctrl+", 4)]
    [InlineData("+A", 0)]
    [InlineData("Ctrl++", 5)]
    [InlineData("A+B", 0)]
    [InlineData("Ctrl+Ctrl+A", 5)]
    [InlineData("Tab*0", 4)]
    [InlineData("Tab*51", 4)]
    [InlineData("Tab*", 4)]
    [InlineData("Tab*x", 4)]
    [InlineData("*3", 0)]
    [InlineData("Enter Foo", 6)]
    [InlineData("!", 0)]
    [InlineData("PrintScreen", 0)]
    [InlineData("VolumeUp", 0)]
    [InlineData("CapsLock", 0)]
    [InlineData("Ctrl+Pause", 5)]
    public void Invalid_input_reports_its_position(string text, int start)
    {
        var error = Error(text);
        Assert.Equal(start, error.Start);
        Assert.True(error.End > error.Start || text.Trim().Length == 0, $"{error.Start}..{error.End}");
        Assert.NotEmpty(error.Message);
    }

    [Fact]
    public void Too_long_input_is_rejected()
    {
        Assert.True(KeyChordParser.Parse(string.Join(' ', Enumerable.Repeat("A", 128))).Ok); // 255 characters
        Assert.Contains("longer than 256", Error(new string('A', 1) + new string(' ', 255) + "B").Message);
    }

    [Fact]
    public void Punctuation_points_to_action_type() => Assert.Contains("action.type", Error(";").Message);

    [Theory]
    [InlineData("Ctrl+Esc")]
    [InlineData("Alt+Tab")]
    [InlineData("Alt+Shift+Tab")]
    [InlineData("Alt+Esc")]
    [InlineData("Ctrl+Shift+Esc")]
    [InlineData("Ctrl+Alt+Delete")]
    [InlineData("Ctrl+Alt+T")]
    [InlineData("Enter Ctrl+Alt+Z")]
    public void Shell_chords_are_blocked(string text) => Assert.NotNull(KeyChordParser.BlockedReason(Ok(text)));

    [Theory]
    [InlineData("Ctrl+S")]
    [InlineData("Alt+F4")]
    [InlineData("Escape")]
    [InlineData("Shift+Esc")]
    [InlineData("Ctrl+Tab")]
    [InlineData("Ctrl+Shift+Tab")]
    [InlineData("Alt+F")]
    public void Application_chords_are_allowed(string text) => Assert.Null(KeyChordParser.BlockedReason(Ok(text)));

    [Fact]
    public void Every_key_name_parses_and_is_canonical()
    {
        Assert.Equal(15 + 24 + 5 + 26 + 10, KeyChordParser.Keys.Count);
        foreach (var key in KeyChordParser.Keys)
        {
            Assert.Equal(key, Ok(key).ToString());
        }
    }
}
