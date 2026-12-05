using System.Drawing.Imaging;
using System.Globalization;

namespace Uix.TestApp.WinForms;

/// <summary>
/// <c>--ocr [--ocr-scale F] [--click-log PATH] [--title T]</c> (S25, D20): a canvas drawn with GDI only (panel <c>OcrCanvas</c>, no UIA
/// children) with known German and English words at known places, for the OCR driver. <c>--ocr-scale 1.5</c> draws everything 1.5×
/// (fonts and positions), like a 150 % display. stdin commands, answered with <c>ok &lt;command&gt;</c> after the output:
/// <list type="bullet">
/// <item><c>rects</c>: one line <c>word &lt;text&gt; &lt;x&gt;,&lt;y&gt;,&lt;w&gt;,&lt;h&gt;</c> per word with its ink rectangle in physical screen pixels.</item>
/// <item><c>cover on|off</c>: an owned top-level window (<c>Uix OCR Cover</c>) covers the word <c>Geheimtext</c> (occlusion, AK-O5).</item>
/// <item><c>exit</c>.</item>
/// </list>
/// The first output line is <c>ready</c> (window shown). Mouse clicks on the canvas go to the click log as <c>click &lt;word|-&gt; &lt;x&gt;,&lt;y&gt;</c> (client pixels). stdin EOF closes it.
/// </summary>
internal sealed class OcrForm : Form
{
    /// <summary>Lines of the canvas; each word is drawn on its own at a measured place, so its ink rectangle is known.</summary>
    private static readonly string[][] Lines =
    [
        ["Rechnung", "Nummer", "4711"],
        ["Kunde", "Müller", "GmbH"],
        ["Netto", "Wert", "Brutto", "Wert"],
        ["Summe", "128,50", "EUR"],
        ["Speichern", "Abbrechen", "Settings"],
        ["Geheimtext", "Sichtbar"],
    ];

    private readonly float _scale;
    private readonly string? _clickLog;
    private readonly CanvasPanel _canvas;
    private readonly List<(string Text, Rectangle Ink)> _words = [];
    private Form? _cover;

    public OcrForm(bool topmost, float scale, string? clickLog, string? title)
    {
        _scale = scale;
        _clickLog = clickLog;
        Text = title ?? "Uix OCR Canvas";
        Name = "OcrForm";
        TopMost = topmost;
        AutoScaleMode = AutoScaleMode.None;
        ClientSize = new Size(S(560), S(330));
        _canvas = new CanvasPanel { Name = "OcrCanvas", Dock = DockStyle.Fill };
        _canvas.Image = Render();
        _canvas.MouseDown += OnCanvasMouseDown;
        Controls.Add(_canvas);
    }

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            if (TopMost)
            {
                cp.ExStyle |= 0x8; // WS_EX_TOPMOST (CLAUDE.md)
            }

            return cp;
        }
    }

    /// <summary>Commands are read once the window is shown (so <c>Invoke</c> works); the line <c>ready</c> says so.</summary>
    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        Console.OutputEncoding = System.Text.Encoding.UTF8; // words with umlauts in "rects"
        Console.Out.WriteLine("ready");
        Console.Out.Flush();
        new Thread(ReadCommands) { IsBackground = true, Name = "OcrCommands" }.Start();
    }

    private int S(float value) => (int)Math.Round(value * _scale);

    private Bitmap Render()
    {
        var bitmap = new Bitmap(S(560), S(330), PixelFormat.Format32bppArgb);
        using var graphics = Graphics.FromImage(bitmap);
        graphics.Clear(Color.White);
        using var font = new Font("Segoe UI", 15f * _scale, GraphicsUnit.Pixel);
        const TextFormatFlags flags = TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine;
        var space = TextRenderer.MeasureText(graphics, "n", font, Size.Empty, flags).Width;
        for (var row = 0; row < Lines.Length; row++)
        {
            var x = S(24);
            var y = S(20 + (row * 48));

            // Words of the third line stand in two groups far apart, so "Wert" is ambiguous and needs an anchor.
            for (var i = 0; i < Lines[row].Length; i++)
            {
                if (row == 2 && i == 2)
                {
                    x = S(300);
                }

                if (row == 4 && i > 0)
                {
                    x += S(60); // separate "buttons"
                }

                var word = Lines[row][i];
                var size = TextRenderer.MeasureText(graphics, word, font, Size.Empty, flags);
                TextRenderer.DrawText(graphics, word, font, new Point(x, y), Color.Black, Color.White, flags);
                _words.Add((word, Ink(bitmap, new Rectangle(x, y, size.Width, size.Height))));
                x += size.Width + (space * 2);
            }
        }

        return bitmap;
    }

    /// <summary>Bounding box of the dark pixels inside the layout box of one word (bitmap coordinates).</summary>
    private static Rectangle Ink(Bitmap bitmap, Rectangle box)
    {
        int left = int.MaxValue, top = int.MaxValue, right = -1, bottom = -1;
        for (var y = Math.Max(0, box.Top - 4); y < Math.Min(bitmap.Height, box.Bottom + 4); y++)
        {
            for (var x = Math.Max(0, box.Left); x < Math.Min(bitmap.Width, box.Right); x++)
            {
                if (bitmap.GetPixel(x, y).G < 128)
                {
                    left = Math.Min(left, x);
                    top = Math.Min(top, y);
                    right = Math.Max(right, x);
                    bottom = Math.Max(bottom, y);
                }
            }
        }

        return right < 0 ? box : Rectangle.FromLTRB(left, top, right + 1, bottom + 1);
    }

    private void OnCanvasMouseDown(object? sender, MouseEventArgs e)
    {
        if (_clickLog is null)
        {
            return;
        }

        var hit = _words.FirstOrDefault(w => w.Ink.Contains(e.Location)).Text ?? "-";
        File.AppendAllText(_clickLog, string.Create(CultureInfo.InvariantCulture, $"click {hit} {e.X},{e.Y}{Environment.NewLine}"));
    }

    private void ReadCommands()
    {
        while (Console.In.ReadLine() is { } line)
        {
            var command = line.Trim();
            if (command.Length == 0)
            {
                continue;
            }

            var output = (string)Invoke(() => Apply(command));
            Console.Out.Write(output);
            Console.Out.WriteLine("ok " + command);
            Console.Out.Flush();
            if (command == "exit")
            {
                return;
            }
        }

        BeginInvoke(Close);
    }

    private string Apply(string command)
    {
        switch (command)
        {
            case "rects":
                var text = new System.Text.StringBuilder();
                foreach (var (word, ink) in _words)
                {
                    var origin = _canvas.PointToScreen(ink.Location);
                    text.Append(CultureInfo.InvariantCulture, $"word {word} {origin.X},{origin.Y},{ink.Width},{ink.Height}{Environment.NewLine}");
                }

                return text.ToString();
            case "cover on":
                var secret = _words.First(w => w.Text == "Geheimtext").Ink;
                var at = _canvas.PointToScreen(new Point(secret.X - S(6), secret.Y - S(6)));
                _cover ??= new Form
                {
                    Text = "Uix OCR Cover",
                    FormBorderStyle = FormBorderStyle.None,
                    ShowInTaskbar = false,
                    StartPosition = FormStartPosition.Manual,
                    BackColor = Color.LightGray,
                    TopMost = TopMost,
                };
                _cover.Bounds = new Rectangle(at, new Size(secret.Width + S(12), secret.Height + S(12)));
                _cover.Show(this);
                _cover.Bounds = new Rectangle(at, new Size(secret.Width + S(12), secret.Height + S(12)));
                return "";
            case "cover off":
                _cover?.Hide();
                return "";
            case "exit":
                Close();
                return "";
            default:
                return "";
        }
    }

    /// <summary>A plain panel that paints the canvas image (GDI only, no child controls, nothing for UIA but the pane itself).</summary>
    private sealed class CanvasPanel : Panel
    {
        public CanvasPanel()
        {
            DoubleBuffered = true;
            AccessibleName = "OcrCanvas";
        }

        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        public Bitmap? Image { get; set; }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            if (Image is not null)
            {
                e.Graphics.DrawImageUnscaled(Image, 0, 0);
            }
        }
    }
}
