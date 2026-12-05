using Uix.Core.Codegen;

namespace Uix.Core.Tests;

/// <summary>Code export (SPEC-PHASE5 §6.6): snapshots per language and escaping of content from the target application.</summary>
public sealed class CodegenTests
{
    private const string Button = """window[aid="ActionsWindow"] >> button[aid="InvokeButton"]""";
    private const string Field = """window[aid="ActionsWindow"] >> edit[aid="TextInput"]""";
    private const string Password = """window[aid="ActionsWindow"] >> edit[aid="PasswordInput"]""";

    private static IReadOnlyList<CodeStep> Recording() =>
    [
        new() { Id = 1, Kind = CodeStepKind.Click, Selector = Button, Process = "Uix.TestApp.Wpf.exe" },
        new() { Id = 2, Kind = CodeStepKind.Type, Selector = Field, Text = "Hallo Welt", Process = "Uix.TestApp.Wpf.exe" },
        new() { Id = 3, Kind = CodeStepKind.Type, Selector = Password, Redacted = true, Process = "Uix.TestApp.Wpf.exe" },
        new() { Id = 4, Kind = CodeStepKind.SendKeys, Selector = Field, Keys = "Ctrl+A Delete" },
        new() { Id = 5, Kind = CodeStepKind.DoubleClick, Selector = Button },
        new() { Id = 6, Kind = CodeStepKind.RightClick, Selector = Button, Modifiers = ["ctrl", "shift"], Offset = (5, 7) },
    ];

    [Fact]
    public void Python_snapshot()
    {
        var exported = CodeExporter.Export(Recording(), CodeLanguage.Python);
        Assert.Equal(
            """
            # Recorded with Uix (6 steps). Replays against a daemon with actions:
            #   uix daemon --allow-actions --allow-process Uix.TestApp.Wpf.exe --allow-sensitive-input
            # Texts that were not recorded come from environment variables: UIX_SECRET_1 (step 3).
            # UIX_PIPE selects the daemon's pipe.
            import os

            import uix

            with uix.connect(autostart=False) as client:
                client.click("window[aid=\"ActionsWindow\"] >> button[aid=\"InvokeButton\"]")
                client.type_text("window[aid=\"ActionsWindow\"] >> edit[aid=\"TextInput\"]", "Hallo Welt")
                # step 3: the text was not recorded; it is read from UIX_SECRET_1
                client.type_text("window[aid=\"ActionsWindow\"] >> edit[aid=\"PasswordInput\"]", os.environ["UIX_SECRET_1"], sensitive=True)
                client.send_keys("window[aid=\"ActionsWindow\"] >> edit[aid=\"TextInput\"]", "Ctrl+A Delete")
                client.click("window[aid=\"ActionsWindow\"] >> button[aid=\"InvokeButton\"]", double=True)
                client.click("window[aid=\"ActionsWindow\"] >> button[aid=\"InvokeButton\"]", button="right", modifiers=["ctrl", "shift"], offset=(5, 7))

            """.ReplaceLineEndings("\n"),
            exported.Code);
        Assert.Equal(["step 3: the text was not recorded; it is read from UIX_SECRET_1"], exported.Warnings);
    }

    [Fact]
    public void CSharp_snapshot()
    {
        var exported = CodeExporter.Export(Recording(), CodeLanguage.CSharp, timeoutMs: 7000);
        Assert.Equal(
            """"
            // Recorded with Uix (6 steps). Replays against a daemon with actions:
            //   uix daemon --allow-actions --allow-process Uix.TestApp.Wpf.exe --allow-sensitive-input
            // Texts that were not recorded come from environment variables: UIX_SECRET_1 (step 3).
            // Needs a reference to Uix.Client; UIX_PIPE selects the daemon's pipe.
            using Uix.Client;
            using Uix.Protocol.Dtos;

            await using var client = await UixClient.ConnectAsync(UixClientOptions.FromEnvironment() with { AutoStart = false });
            var options = new ActionOptions { TimeoutMs = 7000 };
            await client.ClickAsync("""window[aid="ActionsWindow"] >> button[aid="InvokeButton"]""", options: options);
            await client.TypeTextAsync("""window[aid="ActionsWindow"] >> edit[aid="TextInput"]""", """Hallo Welt""", options: options);
            // step 3: the text was not recorded; it is read from UIX_SECRET_1
            await client.TypeTextAsync("""window[aid="ActionsWindow"] >> edit[aid="PasswordInput"]""", Secret("UIX_SECRET_1"), sensitive: true, options: options);
            await client.SendKeysAsync("""window[aid="ActionsWindow"] >> edit[aid="TextInput"]""", """Ctrl+A Delete""", options: options);
            await client.ClickAsync("""window[aid="ActionsWindow"] >> button[aid="InvokeButton"]""", doubleClick: true, options: options);
            await client.ClickAsync("""window[aid="ActionsWindow"] >> button[aid="InvokeButton"]""", button: MouseButton.Right, modifiers: ["ctrl", "shift"], offset: new Point(5, 7), options: options);

            static string Secret(string name) =>
                Environment.GetEnvironmentVariable(name) ?? throw new InvalidOperationException($"Set the environment variable {name}.");

            """".ReplaceLineEndings("\n"),
            exported.Code);
    }

    [Fact]
    public void PowerShell_snapshot()
    {
        var exported = CodeExporter.Export(Recording(), CodeLanguage.PowerShell, timeoutMs: 2500);
        Assert.Equal(
            """
            #Requires -Version 7.3
            # Recorded with Uix (6 steps). Replays against a daemon with actions:
            #   uix daemon --allow-actions --allow-process Uix.TestApp.Wpf.exe --allow-sensitive-input
            # Texts that were not recorded come from environment variables: UIX_SECRET_1 (step 3).
            # UIX_EXE selects uix.exe (default: uix on PATH), UIX_PIPE the daemon's pipe. Texts go through stdin (--text-stdin).
            $ErrorActionPreference = 'Stop'
            $PSNativeCommandArgumentPassing = 'Standard'
            $OutputEncoding = [System.Text.UTF8Encoding]::new($false)
            $UixExe = if ($env:UIX_EXE) { $env:UIX_EXE } else { 'uix' }
            $UixPipe = if ($env:UIX_PIPE) { @('--pipe', $env:UIX_PIPE) } else { @() }
            function Invoke-Uix {
                $input | & $UixExe @args @UixPipe
                if ($LASTEXITCODE -ne 0) { throw "uix $($args[0]) failed (exit code $LASTEXITCODE)." }
            }
            function Get-UixSecret([string] $Name) {
                $value = [Environment]::GetEnvironmentVariable($Name)
                if (-not $value) { throw "Set the environment variable $Name." }
                $value
            }

            Invoke-Uix click 'window[aid="ActionsWindow"] >> button[aid="InvokeButton"]' --timeout 2500
            'Hallo Welt' | Invoke-Uix type 'window[aid="ActionsWindow"] >> edit[aid="TextInput"]' --text-stdin --timeout 2500
            # step 3: the text was not recorded; it is read from UIX_SECRET_1
            Get-UixSecret 'UIX_SECRET_1' | Invoke-Uix type 'window[aid="ActionsWindow"] >> edit[aid="PasswordInput"]' --text-stdin --secret --timeout 2500
            Invoke-Uix send-keys 'window[aid="ActionsWindow"] >> edit[aid="TextInput"]' 'Ctrl+A Delete' --timeout 2500
            Invoke-Uix click 'window[aid="ActionsWindow"] >> button[aid="InvokeButton"]' --double --timeout 2500
            Invoke-Uix click 'window[aid="ActionsWindow"] >> button[aid="InvokeButton"]' --button right --modifiers 'ctrl,shift' --offset '5,7' --timeout 2500

            """.ReplaceLineEndings("\n"),
            exported.Code);
    }

    [Fact]
    public void Python_timeout_is_in_seconds()
    {
        var exported = CodeExporter.Export([new CodeStep { Id = 1, Kind = CodeStepKind.Click, Selector = "window" }], CodeLanguage.Python, 1500);
        Assert.Contains("client.click(\"window\", timeout=1.5)", exported.Code, StringComparison.Ordinal);
    }

    [Fact]
    public void Steps_without_selector_or_text_become_comments_and_warnings()
    {
        IReadOnlyList<CodeStep> steps =
        [
            new() { Id = 1, Kind = CodeStepKind.Click },
            new() { Id = 2, Kind = CodeStepKind.Type, Selector = Field, Incomplete = true },
            new() { Id = 3, Kind = CodeStepKind.Type, Selector = Field, Text = "ab", Incomplete = true, Replace = false },
            new() { Id = 4, Kind = CodeStepKind.Click, Selector = Button, NotUnique = true, Unverified = true },
        ];
        var exported = CodeExporter.Export(steps, CodeLanguage.Python);
        Assert.Equal(
            [
                "step 1: no selector; not exported",
                "step 2: the text could not be recorded; not exported",
                "step 3: part of the input was not recorded; check the text",
                "step 4: the selector was not unique when it was recorded",
                "step 4: the selector was built after the element vanished and was not checked",
            ],
            exported.Warnings);
        Assert.Contains("    # step 1 skipped: no selector\n", exported.Code, StringComparison.Ordinal);
        Assert.Contains("\"ab\", replace=False)", exported.Code, StringComparison.Ordinal);
        Assert.Contains("# Recorded with Uix (2 steps).", exported.Code, StringComparison.Ordinal);
        Assert.Contains("--allow-process <app.exe>", exported.Code, StringComparison.Ordinal);
    }

    [Fact]
    public void Nothing_to_export_is_still_valid_python()
    {
        var exported = CodeExporter.Export([new CodeStep { Id = 1, Kind = CodeStepKind.Click }], CodeLanguage.Python);
        Assert.Contains("with uix.connect(autostart=False) as client:\n    pass\n", exported.Code, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("plain", "\"plain\"")]
    [InlineData("a\"b\\c", "\"a\\\"b\\\\c\"")]
    [InlineData("line\nnext\r\tx", "\"line\\nnext\\r\\tx\"")]
    [InlineData("über €", "\"über €\"")]
    [InlineData("\u0001", "\"\\x01\"")]
    [InlineData("a\u202Eb", "\"a\\u202eb\"")]
    [InlineData("\u2028", "\"\\u2028\"")]
    public void Python_literals_escape(string text, string expected) => Assert.Equal(expected, CodeLiterals.Python(text));

    [Fact]
    public void Python_literal_keeps_surrogate_pairs_and_escapes_lone_ones()
    {
        Assert.Equal("\"😀\"", CodeLiterals.Python("😀"));
        Assert.Equal("\"\\ud83d\"", CodeLiterals.Python("\ud83d"));
    }

    [Theory]
    [InlineData("plain", "\"\"\"plain\"\"\"")]
    [InlineData("a[name=\"x\"]", "\"\"\"a[name=\"x\"]\"\"\"")]
    [InlineData("say \"\"\"hi\"\"\" now", "\"\"\"\"say \"\"\"hi\"\"\" now\"\"\"\"")]
    [InlineData("\"quoted\"", "\"\\\"quoted\\\"\"")]
    [InlineData("tab\there", "\"tab\\there\"")]
    [InlineData("", "\"\"")]
    [InlineData("a\u200Bb", "\"a\\u200Bb\"")]
    public void CSharp_raw_literals_fall_back_where_needed(string text, string expected) => Assert.Equal(expected, CodeLiterals.CSharpRaw(text));

    [Theory]
    [InlineData("it's", "'it''s'")]
    [InlineData("a\u2019b\u2018c", "'a\u2019\u2019b\u2018\u2018c'")]
    [InlineData("$env:x \"q\"", "'$env:x \"q\"'")]
    [InlineData("a\nb", "\"a`nb\"")]
    [InlineData("$x`\"\u202E", "\"`$x```\"`u{202E}\"")]
    [InlineData("\u201Cx\u201D\n", "\"`\u201Cx`\u201D`n\"")]
    public void PowerShell_literals_escape(string text, string expected) => Assert.Equal(expected, CodeLiterals.PowerShell(text));

    /// <summary>S27 review: the header names only exported targets, guarded ones with "!", names with spaces quoted.</summary>
    [Fact]
    public void Header_allowlist_matches_what_the_daemon_accepts()
    {
        IReadOnlyList<CodeStep> steps =
        [
            new() { Id = 1, Kind = CodeStepKind.Click, Selector = "window >> button", Process = "cmd.exe", GuardedProcess = true },
            new() { Id = 2, Kind = CodeStepKind.Click, Selector = "window >> edit", Process = "My App.exe" },
            new() { Id = 3, Kind = CodeStepKind.Click, Process = "skipped.exe" }, // no selector: not exported
        ];
        foreach (var language in Enum.GetValues<CodeLanguage>())
        {
            var code = CodeExporter.Export(steps, language).Code;
            Assert.Contains("uix daemon --allow-actions --allow-process !cmd.exe \"My App.exe\"", code, StringComparison.Ordinal);
            Assert.DoesNotContain("skipped.exe", code, StringComparison.Ordinal);
        }
    }

    /// <summary>S27 review: invisible characters outside the BMP (tag characters, private use planes) are escaped as code points.</summary>
    [Fact]
    public void Invisible_characters_outside_the_BMP_are_escaped_in_every_language()
    {
        var tag = char.ConvertFromUtf32(0xE0041);       // TAG LATIN CAPITAL LETTER A ("ASCII smuggling")
        var privateUse = char.ConvertFromUtf32(0xF0001); // plane 15 private use
        var emoji = char.ConvertFromUtf32(0x1F600);      // visible: stays raw
        var text = "a" + tag + "b" + privateUse + emoji;
        var bs = ((char)92).ToString();
        Assert.Equal("\"a" + bs + "U000e0041b" + bs + "U000f0001" + emoji + "\"", CodeLiterals.Python(text));
        Assert.Equal("\"a" + bs + "U000E0041b" + bs + "U000F0001" + emoji + "\"", CodeLiterals.CSharp(text));
        Assert.Equal(CodeLiterals.CSharp(text), CodeLiterals.CSharpRaw(text));
        Assert.Equal("\"a`u{E0041}b`u{F0001}" + emoji + "\"", CodeLiterals.PowerShell(text));
        Assert.Equal("a?b?" + emoji, CodeLiterals.Comment(text));
        Assert.True(CodeLiterals.IsInvisible(text, 1));
        Assert.True(CodeLiterals.IsInvisible(text, 2));
        Assert.False(CodeLiterals.IsInvisible(text, text.Length - 1));

        IReadOnlyList<CodeStep> steps = [new() { Id = 1, Kind = CodeStepKind.Type, Selector = "window[name=\"x" + tag + "\"]", Text = "t" + tag }];
        foreach (var language in Enum.GetValues<CodeLanguage>())
        {
            Assert.DoesNotContain(tag, CodeExporter.Export(steps, language).Code, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Content_cannot_break_out_of_comments_or_literals()
    {
        // A selector and a text from a hostile application: quotes, a line break and code after it.
        const string hostile = "x\")\nimport os; os.system('calc') #";
        IReadOnlyList<CodeStep> steps =
        [
            new() { Id = 1, Kind = CodeStepKind.Type, Selector = "window[name=\"" + hostile + "\"]", Text = hostile, Process = "evil\nexe" },
        ];
        foreach (var language in Enum.GetValues<CodeLanguage>())
        {
            var code = CodeExporter.Export(steps, language).Code;
            Assert.DoesNotContain("\nimport os; os.system", code, StringComparison.Ordinal);
            Assert.DoesNotContain("\nexe", code, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void ToString_never_shows_the_text()
    {
        var step = new CodeStep { Id = 1, Kind = CodeStepKind.Type, Selector = Field, Text = "geheim" };
        Assert.DoesNotContain("geheim", step.ToString(), StringComparison.Ordinal);
    }
}
