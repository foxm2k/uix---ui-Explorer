using Uix.Core.Actions;
using Uix.Core.Drivers;
using Uix.Daemon.Recorder;
using Uix.Platform.Windows.Input;
using Uix.Protocol.Dtos;
using Uix.Tests.Shared;

namespace Uix.Daemon.Tests;

/// <summary>Key classification, dead-key composition and the fallback selector from a saved chain (S27).</summary>
public sealed class RecorderKeysTests
{
    [Theory]
    [InlineData(0xA0, KeyModifiers.None, false, true, RecorderKeyClass.Modifier)]
    [InlineData(0x14, KeyModifiers.None, false, true, RecorderKeyClass.Modifier)]
    [InlineData('A', KeyModifiers.None, false, true, RecorderKeyClass.Printable)]
    [InlineData('A', KeyModifiers.Shift, false, true, RecorderKeyClass.Printable)]
    [InlineData('Q', KeyModifiers.Ctrl | KeyModifiers.Alt, false, true, RecorderKeyClass.Printable)] // AltGr
    [InlineData('A', KeyModifiers.None, true, true, RecorderKeyClass.Ignored)] // Win held
    [InlineData(0x5B, KeyModifiers.None, false, true, RecorderKeyClass.Ignored)]
    [InlineData(0x20, KeyModifiers.None, false, true, RecorderKeyClass.Printable)]
    [InlineData(0x20, KeyModifiers.None, false, false, RecorderKeyClass.Named)]
    [InlineData(0x08, KeyModifiers.None, false, true, RecorderKeyClass.Editing)]
    [InlineData(0x08, KeyModifiers.None, false, false, RecorderKeyClass.Named)]
    [InlineData('V', KeyModifiers.Ctrl, false, true, RecorderKeyClass.Editing)]
    [InlineData('V', KeyModifiers.Ctrl, false, false, RecorderKeyClass.Named)]
    [InlineData('S', KeyModifiers.Ctrl, false, true, RecorderKeyClass.Named)]
    [InlineData(0x0D, KeyModifiers.None, false, true, RecorderKeyClass.Named)]
    [InlineData(0x09, KeyModifiers.None, false, true, RecorderKeyClass.Named)]
    [InlineData(0x73, KeyModifiers.Alt, false, true, RecorderKeyClass.Named)] // Alt+F4 is a chord the action grammar knows
    [InlineData(0x2E, KeyModifiers.Ctrl | KeyModifiers.Alt, false, false, RecorderKeyClass.Ignored)] // Ctrl+Alt+Delete is blocked
    public void Keys_are_classified(int vk, KeyModifiers held, bool winHeld, bool inField, RecorderKeyClass expected) =>
        Assert.Equal(expected, RecorderKeys.Classify(vk, held, winHeld, inField));

    [Fact]
    public void Chords_use_the_sendKeys_grammar()
    {
        Assert.Equal("Ctrl+Shift+S", RecorderKeys.Chord('S', KeyModifiers.Ctrl | KeyModifiers.Shift)!.ToString());
        Assert.Equal("Enter", RecorderKeys.Chord(0x0D, KeyModifiers.None)!.ToString());
        Assert.Null(RecorderKeys.Chord(0xFF, KeyModifiers.None));
    }

    [Fact]
    public void Dead_keys_compose_with_the_next_character()
    {
        var composer = new DeadKeyComposer();
        Assert.Equal("", composer.Add(new TranslatedKey("^", Dead: true)));
        Assert.True(composer.HasPending);
        Assert.Equal("ê", composer.Add(new TranslatedKey("e", false)));
        Assert.False(composer.HasPending);

        // Dead key + space = the accent itself; dead key + a character without composition = both.
        composer.Add(new TranslatedKey("^", Dead: true));
        Assert.Equal("^", composer.Add(new TranslatedKey(" ", false)));
        composer.Add(new TranslatedKey("^", Dead: true));
        Assert.Equal("^x", composer.Add(new TranslatedKey("x", false)));

        // Already composed by the system: taken as it is.
        composer.Add(new TranslatedKey("´", Dead: true));
        Assert.Equal("é", composer.Add(new TranslatedKey("é", false)));

        // Two dead keys: the first one is typed, the second stays pending.
        composer.Add(new TranslatedKey("`", Dead: true));
        Assert.Equal("`", composer.Add(new TranslatedKey("^", Dead: true)));
        Assert.Equal("â", composer.Add(new TranslatedKey("a", false)));

        Assert.Equal("", composer.Add(TranslatedKey.None));
        composer.Add(new TranslatedKey("^", Dead: true));
        composer.Reset();
        Assert.False(composer.HasPending);
    }

    [Fact]
    public void Translated_keys_never_show_their_text()
    {
        Assert.DoesNotContain("z", new TranslatedKey("z", false).ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("x", FieldValue.Of("xyz").ToString(), StringComparison.Ordinal);
    }

    private static readonly DriverRegistry Drivers = new([new FakeDriver(new FakeNode("pane")), new FakeDriver(new FakeNode("pane"), "cdp")], "uia");

    private static NodeSummary Node(string id, string role, string? aid = null, string? name = null, string tech = "uia") =>
        new() { ElementId = id, Tech = tech, Role = role, AutomationId = aid, Name = name, Pid = 4242, IsOffscreen = false };

    [Fact]
    public void The_fallback_selector_anchors_on_window_and_element()
    {
        var desktop = Node("e:1", "pane", name: "Desktop 1");
        var window = Node("e:2", "window", name: "Mein \"Fenster\"");
        var button = Node("e:3", "button", aid: "ok", name: "OK");
        Assert.Equal("""window[name="Mein \"Fenster\""] >> button[aid="ok"]""", RecorderTargets.FromChain([desktop, window, button], button, Drivers));
        Assert.Equal("""window[name="Mein \"Fenster\""]""", RecorderTargets.FromChain([desktop, window], window, Drivers));

        var web = Node("e:4", "button", name: "Senden", tech: "cdp");
        Assert.Equal("""window[name="Mein \"Fenster\""] >> cdp::button[name="Senden"]""", RecorderTargets.FromChain([desktop, window, web], web, Drivers));

        var anonymousWindow = Node("e:5", "window");
        Assert.Equal(""">> button[aid="ok"]""", RecorderTargets.FromChain([desktop, anonymousWindow, button], button, Drivers));
        Assert.Null(RecorderTargets.FromChain([desktop, window, Node("e:6", "text")], Node("e:6", "text"), Drivers));
    }
}
