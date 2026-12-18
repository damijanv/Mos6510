using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace Mos6510.App.Controls;

/// <summary>
/// Hex dump of all 64 KB: 16 bytes per row plus ASCII, with a scroll bar.
/// Highlights the bytes of the instruction at PC and the bytes written in the last step.
/// Drawn directly (no per-byte UI elements), so it stays fast while the CPU runs.
/// </summary>
public sealed class RamView : Grid
{
    private readonly RamCanvas _canvas = new();
    private readonly ScrollBar _scroll = new() { Orientation = Orientation.Vertical, Minimum = 0, SmallChange = 1 };

    public RamView()
    {
        ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        SetColumn(_scroll, 1);
        Children.Add(_canvas);
        Children.Add(_scroll);

        _scroll.ValueChanged += (_, e) =>
        {
            _canvas.FirstRow = (int)Math.Round(e.NewValue);
            _canvas.InvalidateVisual();
        };
        _canvas.SizeChanged += (_, _) => UpdateScrollBar();
        _canvas.MouseWheel += (_, e) =>
        {
            ScrollToRow(_canvas.FirstRow - Math.Sign(e.Delta) * 3);
            e.Handled = true;
        };
    }

    /// <summary>Address of the first visible byte.</summary>
    public ushort FirstVisibleAddress => (ushort)(_canvas.FirstRow * 16);

    public void Update(Func<ushort, byte> peek, ushort pc, int pcLength, IReadOnlySet<ushort> changed, bool followPc)
    {
        _canvas.Peek = peek;
        _canvas.Pc = pc;
        _canvas.PcLength = pcLength;
        _canvas.Changed = changed;

        if (followPc)
        {
            int row = pc / 16;
            if (row < _canvas.FirstRow || row >= _canvas.FirstRow + _canvas.VisibleRows)
                ScrollToRow(row - 2);
        }
        _canvas.InvalidateVisual();
    }

    /// <summary>Scrolls so that the row containing <paramref name="address"/> is at the top.</summary>
    public void ScrollTo(ushort address) => ScrollToRow(address / 16);

    private void ScrollToRow(int row)
    {
        int max = Math.Max(0, RamCanvas.TotalRows - _canvas.VisibleRows);
        _scroll.Value = Math.Clamp(row, 0, max); // raises ValueChanged → redraw
        _canvas.FirstRow = (int)_scroll.Value;
        _canvas.InvalidateVisual();
    }

    private void UpdateScrollBar()
    {
        int visible = _canvas.VisibleRows;
        _scroll.Maximum = Math.Max(0, RamCanvas.TotalRows - visible);
        _scroll.ViewportSize = visible;
        _scroll.LargeChange = Math.Max(1, visible - 1);
        if (_scroll.Value > _scroll.Maximum) _scroll.Value = _scroll.Maximum;
    }

    private sealed class RamCanvas : FrameworkElement
    {
        public const int TotalRows = 0x10000 / 16;
        private const double PadX = 6;
        private const double FontSize = 13;

        private static readonly Typeface Mono = new(new FontFamily("Consolas"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
        private static readonly Brush TextBrush = Freeze(new SolidColorBrush(Color.FromRgb(0x21, 0x21, 0x21)));
        private static readonly Brush AddressBrush = Freeze(new SolidColorBrush(Color.FromRgb(0x5C, 0x6B, 0xC0)));
        private static readonly Brush DimBrush = Freeze(new SolidColorBrush(Color.FromRgb(0xA0, 0xA0, 0xA0)));
        private static readonly Brush AsciiBrush = Freeze(new SolidColorBrush(Color.FromRgb(0x6D, 0x4C, 0x41)));
        private static readonly Brush ChangedBrush = Freeze(new SolidColorBrush(Color.FromRgb(0xD3, 0x2F, 0x2F)));
        private static readonly Brush ChangedBack = Freeze(new SolidColorBrush(Color.FromRgb(0xFF, 0xEB, 0xEE)));
        private static readonly Brush PcBack = Freeze(new SolidColorBrush(Color.FromRgb(0xFF, 0xF1, 0x76)));
        private static readonly Brush HeaderBack = Freeze(new SolidColorBrush(Color.FromRgb(0xEC, 0xEF, 0xF1)));
        private static readonly Brush StripeBack = Freeze(new SolidColorBrush(Color.FromRgb(0xFA, 0xFA, 0xFA)));

        private double _charWidth;
        private double _rowHeight;

        public Func<ushort, byte>? Peek;
        public ushort Pc;
        public int PcLength = 1;
        public IReadOnlySet<ushort> Changed = new HashSet<ushort>();
        public int FirstRow;

        public RamCanvas()
        {
            ClipToBounds = true;
            var probe = Text("0", TextBrush);
            _charWidth = probe.WidthIncludingTrailingWhitespace;
            _rowHeight = Math.Ceiling(probe.Height) + 2;
        }

        public int VisibleRows => Math.Max(1, (int)((ActualHeight - _rowHeight - 2) / _rowHeight));

        // Column (in characters) of byte i within a row: "AAAA  " then 8 bytes, a gap, 8 bytes.
        private static int ByteColumn(int i) => 6 + i * 3 + (i >= 8 ? 1 : 0);
        private const int AsciiColumn = 6 + 16 * 3 + 2;

        protected override void OnRender(DrawingContext dc)
        {
            dc.DrawRectangle(Brushes.White, null, new Rect(RenderSize));

            // Header
            dc.DrawRectangle(HeaderBack, null, new Rect(0, 0, ActualWidth, _rowHeight));
            var header = new char[AsciiColumn + 16];
            Array.Fill(header, ' ');
            "Addr".CopyTo(0, header, 0, 4);
            for (int i = 0; i < 16; i++)
            {
                header[ByteColumn(i)] = '+';
                header[ByteColumn(i) + 1] = "0123456789ABCDEF"[i];
            }
            "ASCII".CopyTo(0, header, AsciiColumn, 5);
            dc.DrawText(Text(new string(header), DimBrush), new Point(PadX, 1));

            if (Peek is null) return;

            int rows = VisibleRows;
            for (int r = 0; r < rows; r++)
            {
                int row = FirstRow + r;
                if (row >= TotalRows) break;
                double y = _rowHeight * (r + 1) + 1;
                ushort rowAddr = (ushort)(row * 16);

                if (row % 2 == 1) dc.DrawRectangle(StripeBack, null, new Rect(0, y, ActualWidth, _rowHeight));

                var chars = new char[AsciiColumn + 16];
                Array.Fill(chars, ' ');
                rowAddr.ToString("X4").CopyTo(0, chars, 0, 4);

                var changedCols = new List<int>();
                for (int i = 0; i < 16; i++)
                {
                    ushort addr = (ushort)(rowAddr + i);
                    byte b = Peek(addr);
                    b.ToString("X2").CopyTo(0, chars, ByteColumn(i), 2);
                    chars[AsciiColumn + i] = b is >= 0x20 and < 0x7F ? (char)b : '.';

                    bool isPc = (ushort)(addr - Pc) < PcLength;
                    if (isPc)
                    {
                        dc.DrawRectangle(PcBack, null, CellRect(ByteColumn(i), 2, y));
                        dc.DrawRectangle(PcBack, null, CellRect(AsciiColumn + i, 1, y));
                    }
                    if (Changed.Contains(addr))
                    {
                        changedCols.Add(i);
                        if (!isPc)
                        {
                            dc.DrawRectangle(ChangedBack, null, CellRect(ByteColumn(i), 2, y));
                            dc.DrawRectangle(ChangedBack, null, CellRect(AsciiColumn + i, 1, y));
                        }
                    }
                }

                var text = Text(new string(chars), TextBrush);
                text.SetForegroundBrush(AddressBrush, 0, 4);
                text.SetForegroundBrush(AsciiBrush, AsciiColumn, 16);
                foreach (int i in changedCols)
                {
                    text.SetForegroundBrush(ChangedBrush, ByteColumn(i), 2);
                    text.SetFontWeight(FontWeights.Bold, ByteColumn(i), 2);
                    text.SetForegroundBrush(ChangedBrush, AsciiColumn + i, 1);
                }
                dc.DrawText(text, new Point(PadX, y));
            }
        }

        private Rect CellRect(int column, int width, double y) =>
            new(PadX + column * _charWidth - 1.5, y, width * _charWidth + 3, _rowHeight);

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            ToolTip = AddressAt(e.GetPosition(this)) is ushort a && Peek is not null
                ? $"${a:X4} = ${Peek(a):X2} ({Peek(a)})"
                : null;
        }

        private ushort? AddressAt(Point p)
        {
            int r = (int)((p.Y - 1) / _rowHeight) - 1;
            if (r < 0) return null;
            int col = (int)((p.X - PadX) / _charWidth);
            int row = FirstRow + r;
            if (row >= TotalRows) return null;
            for (int i = 0; i < 16; i++)
            {
                if (col >= ByteColumn(i) && col < ByteColumn(i) + 2) return (ushort)(row * 16 + i);
                if (col == AsciiColumn + i) return (ushort)(row * 16 + i);
            }
            return null;
        }

        private FormattedText Text(string s, Brush brush) =>
            new(s, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Mono, FontSize, brush,
                VisualTreeHelper.GetDpi(this).PixelsPerDip);

        private static Brush Freeze(SolidColorBrush b)
        {
            b.Freeze();
            return b;
        }
    }
}
