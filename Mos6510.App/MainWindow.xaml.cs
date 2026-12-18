using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ICSharpCode.AvalonEdit.Rendering;
using Microsoft.Win32;
using Mos6510.App.Editor;
using Mos6510.App.ViewModels;
using Mos6510.Core;

namespace Mos6510.App;

public partial class MainWindow : Window
{
    private readonly MainViewModel _vm = new();
    private readonly BreakpointManager _breakpoints;
    private readonly BreakpointMargin _margin;
    private readonly LineHighlightRenderer _lineHighlighter;
    private string? _filePath;
    private int? _shownLine;
    private readonly WriteableBitmap _screenBitmap = new(VicII.Width, VicII.Height, 96, 96, PixelFormats.Bgra32, null);
    private readonly uint[] _screenPixels = new uint[VicII.Width * VicII.Height];
    private bool _loadingSample;

    private static readonly string SettingsFolder =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Mos6510");
    private static readonly string CharRomSetting = Path.Combine(SettingsFolder, "chargen-path.txt");

    public MainWindow()
    {
        InitializeComponent();
        DataContext = _vm;

        // Editor: highlighting, breakpoint margin, current-line background.
        Editor.SyntaxHighlighting = AsmHighlighting.Create();
        Editor.Options.ConvertTabsToSpaces = true;
        Editor.Options.IndentationSize = 8;
        Editor.Options.HighlightCurrentLine = false;
        Editor.Text = SampleProgram.Source;

        _breakpoints = new BreakpointManager(Editor.Document);
        _margin = new BreakpointMargin(_breakpoints, () => _vm.CurrentLine);
        _lineHighlighter = new LineHighlightRenderer(_breakpoints, () => _vm.CurrentLine);
        Editor.TextArea.LeftMargins.Insert(0, _margin);
        Editor.TextArea.TextView.BackgroundRenderers.Add(_lineHighlighter);
        _breakpoints.Changed += () => Editor.TextArea.TextView.InvalidateLayer(KnownLayer.Background);

        Editor.TextChanged += (_, _) =>
        {
            _vm.SourceDirty = true;
            if (_lineHighlighter.ErrorLines.Count > 0)
            {
                _lineHighlighter.ErrorLines.Clear();
                Editor.TextArea.TextView.InvalidateLayer(KnownLayer.Background);
            }
        };

        // View model wiring.
        _vm.SourceProvider = () => Editor.Text;
        _vm.BreakpointLinesProvider = () => _breakpoints.Lines;
        _vm.Refreshed += OnRefreshed;
        _vm.ProgramLoaded += start => Ram.ScrollTo((ushort)(start & 0xFFF0));
        _vm.Errors.CollectionChanged += (_, _) =>
        {
            _lineHighlighter.ErrorLines = _vm.Errors.Select(e => e.Line).ToHashSet();
            Editor.TextArea.TextView.InvalidateLayer(KnownLayer.Background);
        };

        // Fit the window on smaller or scaled screens.
        var area = SystemParameters.WorkArea;
        Width = Math.Min(Width, area.Width - 20);
        Height = Math.Min(Height, area.Height - 20);

        // Screen and samples.
        ScreenImage.Source = _screenBitmap;
        _loadingSample = true;
        SampleBox.ItemsSource = SampleProgram.All.Select(s => s.Name).ToList();
        SampleBox.SelectedIndex = 0;
        _loadingSample = false;
        LoadSavedCharacterRom();

        PreviewKeyDown += OnPreviewKeyDown;
        Loaded += (_, _) =>
        {
            _vm.Assemble();
            Editor.Focus();
        };
    }

    private void OnRefreshed()
    {
        if (ScreenVisible) RenderScreen();
        else Ram.Update(_vm.Memory.Peek, _vm.Cpu.PC, _vm.CurrentInstructionLength, _vm.LastChanged, FollowPcBox.IsChecked == true);

        // Keep the SP row of the stack visible.
        StackList.ScrollIntoView(_vm.Stack[Math.Max(0, 0xFF - _vm.Cpu.SP - 3)]);
        StackList.ScrollIntoView(_vm.Stack[0xFF - _vm.Cpu.SP]);

        // Current line in the editor.
        if (_vm.CurrentLine != _shownLine)
        {
            _shownLine = _vm.CurrentLine;
            if (_shownLine is int line && line <= Editor.Document.LineCount && (!_vm.IsRunning || _vm.SpeedExponent < 3))
                Editor.ScrollToLine(line);
            Editor.TextArea.TextView.InvalidateLayer(KnownLayer.Background);
            _margin.InvalidateVisual();
        }
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        bool handled = true;
        switch (key)
        {
            case Key.F5: Execute(_vm.RunCommand); break;
            case Key.F6: Execute(_vm.PauseCommand); break;
            case Key.F7: Execute(_vm.AssembleCommand); break;
            case Key.F8: Execute(_vm.ResetCommand); break;
            case Key.F10:
            case Key.F11: Execute(_vm.StepCommand); break;
            case Key.F9: _breakpoints.Toggle(Editor.TextArea.Caret.Line); _margin.InvalidateVisual(); break;
            case Key.S when Keyboard.Modifiers == ModifierKeys.Control: Save_Click(this, new RoutedEventArgs()); break;
            default: handled = false; break;
        }
        e.Handled = handled;
    }

    private static void Execute(ICommand command)
    {
        if (command.CanExecute(null)) command.Execute(null);
    }

    // ---------------- Memory panel ----------------

    private void Goto_Click(object sender, RoutedEventArgs e) => GotoTypedAddress();

    private void GotoBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) GotoTypedAddress();
    }

    private void GotoTypedAddress()
    {
        string text = GotoBox.Text.Trim().TrimStart('$');
        if (text.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) text = text[2..];
        if (ushort.TryParse(text, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out ushort address))
        {
            DisableFollowPc();
            Ram.ScrollTo(address);
        }
        else
        {
            MessageBox.Show(this, "Type a hex address from 0 to FFFF, for example C000.", "Go to address",
                MessageBoxButton.OK, MessageBoxImage.Information);
        }
    }

    private void GotoZeroPage_Click(object sender, RoutedEventArgs e) { DisableFollowPc(); Ram.ScrollTo(0x0000); }
    private void GotoStack_Click(object sender, RoutedEventArgs e) { DisableFollowPc(); Ram.ScrollTo(0x0100); }
    private void GotoPc_Click(object sender, RoutedEventArgs e) => Ram.ScrollTo((ushort)(_vm.Cpu.PC & 0xFFF0));

    private void GotoProgram_Click(object sender, RoutedEventArgs e)
    {
        DisableFollowPc();
        Ram.ScrollTo((ushort)((_vm.Program?.StartAddress ?? 0) & 0xFFF0));
    }

    private void FollowPc_Click(object sender, RoutedEventArgs e) => OnRefreshed();

    private void DisableFollowPc() => FollowPcBox.IsChecked = false;

    // ---------------- Errors ----------------

    private void ErrorList_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (ErrorList.SelectedItem is not AssemblerError error || error.Line > Editor.Document.LineCount) return;
        var line = Editor.Document.GetLineByNumber(error.Line);
        Editor.Select(line.Offset, line.Length);
        Editor.ScrollToLine(error.Line);
        Editor.Focus();
    }

    // ---------------- Files ----------------

    private const string FileFilter = "Assembly source (*.asm;*.s;*.a65)|*.asm;*.s;*.a65|Text files (*.txt)|*.txt|All files (*.*)|*.*";

    private void Open_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Filter = FileFilter };
        if (dialog.ShowDialog(this) != true) return;
        _vm.Pause(null);
        Editor.Text = File.ReadAllText(dialog.FileName);
        _breakpoints.Clear();
        SetFile(dialog.FileName);
        _vm.Assemble();
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        string? path = _filePath;
        if (path is null)
        {
            var dialog = new SaveFileDialog { Filter = FileFilter, FileName = "program.asm" };
            if (dialog.ShowDialog(this) != true) return;
            path = dialog.FileName;
        }
        File.WriteAllText(path, Editor.Text);
        SetFile(path);
    }

    private void SetFile(string path)
    {
        _filePath = path;
        FileLabel.Text = path;
    }

    // ---------------- Samples ----------------

    private void SampleBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loadingSample || SampleBox.SelectedIndex < 0) return;
        var (name, source) = SampleProgram.All[SampleBox.SelectedIndex];
        _vm.Pause(null);
        Editor.Text = source;
        _breakpoints.Clear();
        _filePath = null;
        FileLabel.Text = $"(sample: {name})";
        _vm.Assemble();

        // The screen demos are best watched on the Screen tab.
        ViewTabs.SelectedIndex = SampleBox.SelectedIndex == 0 ? 0 : 1;
        Editor.Focus();
    }

    // ---------------- Screen ----------------

    private bool ScreenVisible => ViewTabs.SelectedIndex == 1;

    private void ViewTabs_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (e.OriginalSource == ViewTabs && IsLoaded) OnRefreshed();
    }

    private void RenderScreen()
    {
        _vm.Vic.Render(_screenPixels);
        _screenBitmap.WritePixels(new Int32Rect(0, 0, VicII.Width, VicII.Height), _screenPixels, VicII.Width * 4, 0);
        ScreenInfo.Text = _vm.Vic.Describe();
    }

    private void LoadCharRom_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "Load C64 character ROM (4096 bytes)",
            Filter = "ROM files (*.bin;*.rom;chargen*)|*.bin;*.rom;chargen*|All files (*.*)|*.*",
        };
        if (dialog.ShowDialog(this) != true) return;
        if (!TryUseCharacterRom(dialog.FileName, out string error))
        {
            MessageBox.Show(this, error, "Character ROM", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        Directory.CreateDirectory(SettingsFolder);
        File.WriteAllText(CharRomSetting, dialog.FileName);
        OnRefreshed();
    }

    private void BuiltInCharRom_Click(object sender, RoutedEventArgs e)
    {
        _vm.Vic.UseBuiltInCharacterRom();
        CharRomLabel.Text = "built-in font";
        if (File.Exists(CharRomSetting)) File.Delete(CharRomSetting);
        OnRefreshed();
    }

    private void LoadSavedCharacterRom()
    {
        if (!File.Exists(CharRomSetting)) return;
        string path = File.ReadAllText(CharRomSetting).Trim();
        if (!TryUseCharacterRom(path, out _))
            CharRomLabel.Text = "built-in font (saved ROM file not found)";
    }

    private bool TryUseCharacterRom(string path, out string error)
    {
        error = "";
        try
        {
            var data = File.ReadAllBytes(path);
            if (data.Length != CharacterRom.Size)
            {
                error = $"'{Path.GetFileName(path)}' has {data.Length} bytes; a C64 character ROM has {CharacterRom.Size}.";
                return false;
            }
            _vm.Vic.CharacterRom = data;
            CharRomLabel.Text = path;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            error = ex.Message;
            return false;
        }
    }
}
