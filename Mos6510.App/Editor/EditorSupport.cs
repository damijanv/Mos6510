using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Xml;
using ICSharpCode.AvalonEdit.Document;
using ICSharpCode.AvalonEdit.Editing;
using ICSharpCode.AvalonEdit.Highlighting;
using ICSharpCode.AvalonEdit.Highlighting.Xshd;
using ICSharpCode.AvalonEdit.Rendering;
using Mos6510.Core;

namespace Mos6510.App.Editor;

public static class AsmHighlighting
{
    /// <summary>Builds the syntax highlighting for 6510 assembly (mnemonics come from the opcode table).</summary>
    public static IHighlightingDefinition Create()
    {
        string words = string.Concat(OpcodeTable.Mnemonics.Select(m => $"<Word>{m}</Word>"));
        string xshd = $$"""
            <SyntaxDefinition name="6510 Assembly" xmlns="http://icsharpcode.net/sharpdevelop/syntaxdefinition/2008">
              <Color name="Comment" foreground="#6A9955" fontStyle="italic" />
              <Color name="Mnemonic" foreground="#0033B3" fontWeight="bold" />
              <Color name="Directive" foreground="#9C27B0" />
              <Color name="Number" foreground="#C2185B" />
              <Color name="String" foreground="#A0522D" />
              <Color name="Label" foreground="#00796B" fontWeight="bold" />
              <Color name="Register" foreground="#E65100" />
              <RuleSet ignoreCase="true">
                <Span color="Comment" begin=";" />
                <Span color="String"><Begin>"</Begin><End>"</End></Span>
                <Keywords color="Mnemonic">{{words}}</Keywords>
                <Rule color="Directive">\*\s*=|\.[a-zA-Z]+</Rule>
                <Rule color="Label">^[A-Za-z_@][A-Za-z0-9_.@]*:?</Rule>
                <Rule color="Number">\#?(\$[0-9a-fA-F]+|%[01]+|\b[0-9]+\b|'.')</Rule>
                <Rule color="Register">(?&lt;=,\s*)[xyXY]\b</Rule>
              </RuleSet>
            </SyntaxDefinition>
            """;
        using var reader = XmlReader.Create(new StringReader(xshd));
        return HighlightingLoader.Load(reader, HighlightingManager.Instance);
    }
}

/// <summary>Breakpoints stored as text anchors, so they move with their line while editing.</summary>
public sealed class BreakpointManager(TextDocument document)
{
    private readonly List<TextAnchor> _anchors = new();

    public event Action? Changed;

    public IReadOnlyCollection<int> Lines =>
        _anchors.Where(a => !a.IsDeleted).Select(a => a.Line).ToHashSet();

    public bool Contains(int line) => _anchors.Any(a => !a.IsDeleted && a.Line == line);

    public void Toggle(int line)
    {
        _anchors.RemoveAll(a => a.IsDeleted);
        var existing = _anchors.Where(a => a.Line == line).ToList();
        if (existing.Count > 0)
        {
            foreach (var a in existing) _anchors.Remove(a);
        }
        else
        {
            var anchor = document.CreateAnchor(document.GetLineByNumber(line).Offset);
            anchor.MovementType = AnchorMovementType.AfterInsertion;
            anchor.SurviveDeletion = false;
            _anchors.Add(anchor);
        }
        Changed?.Invoke();
    }

    public void Clear()
    {
        _anchors.Clear();
        Changed?.Invoke();
    }
}

/// <summary>Left margin showing breakpoints (red dots, click to toggle) and the current line (arrow).</summary>
public sealed class BreakpointMargin(BreakpointManager breakpoints, Func<int?> currentLine) : AbstractMargin
{
    private static readonly Brush Background = Frozen(Color.FromRgb(0xEE, 0xEE, 0xEE));
    private static readonly Brush BreakpointBrush = Frozen(Color.FromRgb(0xE5, 0x39, 0x35));
    private static readonly Brush ArrowBrush = Frozen(Color.FromRgb(0xFF, 0xC1, 0x07));
    private static readonly Pen ArrowPen = new(Frozen(Color.FromRgb(0x8D, 0x6E, 0x00)), 1);

    protected override Size MeasureOverride(Size availableSize) => new(18, 0);

    protected override HitTestResult HitTestCore(PointHitTestParameters hitTestParameters) =>
        new PointHitTestResult(this, hitTestParameters.HitPoint);

    protected override void OnTextViewChanged(TextView oldTextView, TextView newTextView)
    {
        if (oldTextView is not null) oldTextView.VisualLinesChanged -= OnVisualLinesChanged;
        base.OnTextViewChanged(oldTextView, newTextView);
        if (newTextView is not null) newTextView.VisualLinesChanged += OnVisualLinesChanged;
        InvalidateVisual();
    }

    private void OnVisualLinesChanged(object? sender, EventArgs e) => InvalidateVisual();

    protected override void OnRender(DrawingContext dc)
    {
        dc.DrawRectangle(Background, null, new Rect(RenderSize));
        var view = TextView;
        if (view is null || !view.VisualLinesValid) return;

        int? current = currentLine();
        foreach (var line in view.VisualLines)
        {
            int number = line.FirstDocumentLine.LineNumber;
            double top = line.VisualTop - view.VerticalOffset;
            double mid = top + line.Height / 2;

            if (breakpoints.Contains(number))
                dc.DrawEllipse(BreakpointBrush, null, new Point(9, mid), 6, 6);

            if (number == current)
            {
                var arrow = new StreamGeometry();
                using (var g = arrow.Open())
                {
                    g.BeginFigure(new Point(3, mid - 5), true, true);
                    g.LineTo(new Point(10, mid - 5), true, false);
                    g.LineTo(new Point(15, mid), true, false);
                    g.LineTo(new Point(10, mid + 5), true, false);
                    g.LineTo(new Point(3, mid + 5), true, false);
                }
                arrow.Freeze();
                dc.DrawGeometry(ArrowBrush, ArrowPen, arrow);
            }
        }
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        var view = TextView;
        if (view is null) return;
        var line = view.GetVisualLineFromVisualTop(e.GetPosition(view).Y + view.VerticalOffset);
        if (line is null) return;
        breakpoints.Toggle(line.FirstDocumentLine.LineNumber);
        InvalidateVisual();
        e.Handled = true;
    }

    private static Brush Frozen(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }
}

/// <summary>Paints the background of the current line, breakpoint lines and lines with errors.</summary>
public sealed class LineHighlightRenderer(BreakpointManager breakpoints, Func<int?> currentLine) : IBackgroundRenderer
{
    private static readonly Brush CurrentBrush = Frozen(Color.FromRgb(0xFF, 0xF5, 0x9D));
    private static readonly Brush BreakpointBrush = Frozen(Color.FromRgb(0xFF, 0xCD, 0xD2));
    private static readonly Brush ErrorBrush = Frozen(Color.FromArgb(0x60, 0xFF, 0x98, 0x00));

    public HashSet<int> ErrorLines { get; set; } = new();

    public KnownLayer Layer => KnownLayer.Background;

    public void Draw(TextView textView, DrawingContext dc)
    {
        if (!textView.VisualLinesValid) return;
        int? current = currentLine();
        foreach (var line in textView.VisualLines)
        {
            int number = line.FirstDocumentLine.LineNumber;
            Brush? brush = number == current ? CurrentBrush
                : breakpoints.Contains(number) ? BreakpointBrush
                : ErrorLines.Contains(number) ? ErrorBrush
                : null;
            if (brush is null) continue;
            dc.DrawRectangle(brush, null, new Rect(0, line.VisualTop - textView.ScrollOffset.Y, textView.ActualWidth, line.Height));
        }
    }

    private static Brush Frozen(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }
}
