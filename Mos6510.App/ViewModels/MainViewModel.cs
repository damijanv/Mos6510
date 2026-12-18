using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Windows.Input;
using System.Windows.Threading;
using Mos6510.Core;

namespace Mos6510.App.ViewModels;

/// <summary>
/// Owns the emulated machine (CPU + memory), assembles the editor's source, and drives
/// stepping and running. The window supplies the source text and breakpoint lines.
/// </summary>
public sealed class MainViewModel : ObservableObject
{
    private const double C64SpeedExponent = 7; // real time: 985,248 cycles per second (PAL)
    private const double MaxSpeedExponent = 8; // slider end = unlimited
    private const double C64ClockHz = 985_248;

    private readonly Assembler _assembler = new();
    private readonly DispatcherTimer _timer;
    private readonly Stopwatch _clock = new();
    private TimeSpan _lastTick;
    private double _budget;
    private bool _firstStepOfRun;
    private Snapshot _before;

    private AssemblyResult? _program;
    private bool _isRunning;
    private bool _stopOnBrk = true;
    private double _speedExponent = C64SpeedExponent;
    private string _status = "Ready.";
    private string _nextInstruction = "";
    private string _counters = "";
    private string _stackSummary = "";
    private int? _currentLine;

    private readonly record struct Snapshot(byte A, byte X, byte Y, byte SP, ushort PC, byte P);

    public MainViewModel()
    {
        Cpu = new Cpu6510(Memory);
        Vic = new VicII(Memory, () => Cpu.Cycles);

        Registers =
        [
            new RegisterItem("A", 8, "Accumulator"),
            new RegisterItem("X", 8, "Index register X"),
            new RegisterItem("Y", 8, "Index register Y"),
            new RegisterItem("SP", 8, "Stack pointer (stack is at $0100 + SP)"),
            new RegisterItem("PC", 16, "Program counter"),
        ];
        Flags =
        [
            new FlagItem("N", 7, "Negative: bit 7 of the result"),
            new FlagItem("V", 6, "Overflow: signed result out of range"),
            new FlagItem("-", 5, "Unused: always 1"),
            new FlagItem("B", 4, "Break: only exists in copies of P pushed to the stack (1 for PHP/BRK)"),
            new FlagItem("D", 3, "Decimal mode for ADC/SBC"),
            new FlagItem("I", 2, "Interrupt disable: IRQ is ignored while set"),
            new FlagItem("Z", 1, "Zero: the result was zero"),
            new FlagItem("C", 0, "Carry"),
        ];
        Stack = Enumerable.Range(0, 256).Select(i => new StackEntry((ushort)(0x01FF - i))).ToArray();

        AssembleCommand = new RelayCommand(() => Assemble());
        ResetCommand = new RelayCommand(Reset);
        StepCommand = new RelayCommand(Step, () => !IsRunning);
        RunCommand = new RelayCommand(Run, () => !IsRunning);
        PauseCommand = new RelayCommand(() => Pause("Paused."), () => IsRunning);

        _timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(15) };
        _timer.Tick += (_, _) => Tick();

        VicII.ApplyPowerOnState(Memory);
        Cpu.Reset();
        TakeSnapshot();
        Refresh();
    }

    // ---------------- Machine ----------------

    public Memory Memory { get; } = new();
    public Cpu6510 Cpu { get; }
    public VicII Vic { get; }

    public RegisterItem[] Registers { get; }
    public FlagItem[] Flags { get; }
    public StackEntry[] Stack { get; }
    public ObservableCollection<AssemblerError> Errors { get; } = new();

    public AssemblyResult? Program { get => _program; private set => SetField(ref _program, value); }

    /// <summary>Addresses written during the last step (or the last screen update while running).</summary>
    public IReadOnlySet<ushort> LastChanged { get; private set; } = new HashSet<ushort>();

    /// <summary>Length of the instruction at PC, for highlighting it in the RAM view.</summary>
    public int CurrentInstructionLength { get; private set; } = 1;

    // ---------------- Supplied by the window ----------------

    public Func<string> SourceProvider { get; set; } = () => "";
    public Func<IEnumerable<int>> BreakpointLinesProvider { get; set; } = () => [];

    /// <summary>Set when the editor text changed after the last assembly.</summary>
    public bool SourceDirty { get; set; } = true;

    /// <summary>Raised after every UI update of the machine state.</summary>
    public event Action? Refreshed;

    /// <summary>Raised after a program was assembled and loaded (argument: start address).</summary>
    public event Action<ushort>? ProgramLoaded;

    // ---------------- Bindable state ----------------

    public ICommand AssembleCommand { get; }
    public ICommand ResetCommand { get; }
    public ICommand StepCommand { get; }
    public ICommand RunCommand { get; }
    public ICommand PauseCommand { get; }

    public bool IsRunning
    {
        get => _isRunning;
        private set
        {
            if (SetField(ref _isRunning, value)) CommandManager.InvalidateRequerySuggested();
        }
    }

    public bool StopOnBrk { get => _stopOnBrk; set => SetField(ref _stopOnBrk, value); }

    /// <summary>Run speed as a power of ten (instructions per second); the top of the scale means no limit.</summary>
    public double SpeedExponent
    {
        get => _speedExponent;
        set
        {
            if (SetField(ref _speedExponent, value)) OnPropertyChanged(nameof(SpeedText));
        }
    }

    public string SpeedText => SpeedExponent >= MaxSpeedExponent - 0.01 ? "max speed"
        : SpeedExponent >= C64SpeedExponent - 0.01 ? "C64 speed (0.985 MHz)"
        : $"{Math.Round(Math.Pow(10, SpeedExponent)):N0} instr/s";

    public string Status { get => _status; private set => SetField(ref _status, value); }
    public string NextInstruction { get => _nextInstruction; private set => SetField(ref _nextInstruction, value); }
    public string Counters { get => _counters; private set => SetField(ref _counters, value); }
    public string StackSummary { get => _stackSummary; private set => SetField(ref _stackSummary, value); }
    public string StatusRegisterHex => $"P = ${Cpu.P:X2}";

    /// <summary>Source line of the instruction at PC, or null if PC is outside the program.</summary>
    public int? CurrentLine { get => _currentLine; private set => SetField(ref _currentLine, value); }

    // ---------------- Commands ----------------

    /// <summary>Assembles the editor text; on success loads it and resets the CPU.</summary>
    public bool Assemble()
    {
        Pause(null);
        var result = _assembler.Assemble(SourceProvider());
        SourceDirty = false;

        Errors.Clear();
        foreach (var e in result.Errors) Errors.Add(e);

        if (!result.Success)
        {
            Program = null;
            Status = $"Assembly failed: {result.Errors.Count} error(s). Double-click an error to jump to its line.";
            Refresh();
            return false;
        }

        Program = result;
        LoadAndReset();
        var first = result.Lines.Count > 0 ? result.Lines.Min(l => l.Address) : result.StartAddress;
        var last = result.Lines.Count > 0 ? result.Lines.Max(l => l.Address + l.Bytes.Length - 1) : result.StartAddress;
        Status = $"Assembled {result.ByteCount} bytes (${first:X4}-${last:X4}). Start address ${result.StartAddress:X4}.";
        ProgramLoaded?.Invoke(result.StartAddress);
        return true;
    }

    /// <summary>Reloads the program into cleared memory and resets the CPU.</summary>
    public void Reset()
    {
        if (SourceDirty || Program is null)
        {
            Assemble();
            return;
        }
        LoadAndReset();
        Status = $"Reset. Program reloaded, PC = ${Cpu.PC:X4}.";
    }

    public void Step()
    {
        if (IsRunning) return;
        if (SourceDirty || Program is null)
        {
            if (Assemble()) Status = "Source changed: re-assembled and reset. Press Step again to execute.";
            return;
        }

        string? reason = StopReason(ignoreBreakpoints: true);
        if (reason is not null)
        {
            Status = reason;
            return;
        }

        TakeSnapshot();
        var disasm = Disassembler.Disassemble(Memory.Peek, Cpu.PC).Text;
        int cycles = Cpu.Step();
        Refresh();
        Status = $"Executed {disasm} ({cycles} cycles).";
    }

    public void Run()
    {
        if (IsRunning) return;
        if ((SourceDirty || Program is null) && !Assemble()) return;

        string? reason = StopReason(ignoreBreakpoints: true);
        if (reason is not null)
        {
            Status = reason;
            return;
        }

        IsRunning = true;
        _firstStepOfRun = true;
        _budget = 0;
        _clock.Restart();
        _lastTick = TimeSpan.Zero;
        Status = "Running... (F6 to pause)";
        _timer.Start();
    }

    public void Pause(string? status)
    {
        if (!IsRunning) return;
        _timer.Stop();
        IsRunning = false;
        if (status is not null) Status = status;
    }

    // ---------------- Execution ----------------

    private void LoadAndReset()
    {
        Pause(null);
        Memory.Clear();
        VicII.ApplyPowerOnState(Memory);
        if (Program is not null)
        {
            Program.LoadInto(Memory);
            // Point the reset vector at the program unless the program sets it itself.
            if (!Program.Writes(Cpu6510.ResetVector) && !Program.Writes(Cpu6510.ResetVector + 1))
                Memory.Load(Cpu6510.ResetVector, [(byte)Program.StartAddress, (byte)(Program.StartAddress >> 8)]);
        }
        Cpu.Reset();
        Memory.ClearChanges();
        TakeSnapshot();
        Refresh();
    }

    private void Tick()
    {
        var now = _clock.Elapsed;
        double seconds = (now - _lastTick).TotalSeconds;
        _lastTick = now;

        // The budget counts instructions, or cycles at C64 speed (so timing loops behave as on the real machine).
        bool unlimited = SpeedExponent >= MaxSpeedExponent - 0.01;
        bool realTime = !unlimited && SpeedExponent >= C64SpeedExponent - 0.01;
        double rate = realTime ? C64ClockHz : Math.Pow(10, SpeedExponent);
        if (!unlimited) _budget = Math.Min(_budget + rate * seconds, Math.Max(rate / 5, 1.5)); // catch up at most 0.2 s

        var deadline = now + TimeSpan.FromMilliseconds(12);
        var breakpoints = BreakpointAddresses();
        long executed = 0;
        string? stop = null;

        while (unlimited || _budget >= 1)
        {
            if ((executed & 0x3FF) == 0x3FF && _clock.Elapsed > deadline) break;

            stop = StopReason(ignoreBreakpoints: _firstStepOfRun, breakpoints);
            if (stop is not null) break;

            if (executed == 0) TakeSnapshot();
            int cycles = Cpu.Step();
            _budget -= realTime ? cycles : 1;
            executed++;
            _firstStepOfRun = false;
        }

        if (stop is not null) Pause(stop);
        if (executed > 0 || stop is not null) Refresh();
    }

    /// <summary>Why execution must not continue at the current PC, or null.</summary>
    private string? StopReason(bool ignoreBreakpoints, HashSet<ushort>? breakpoints = null)
    {
        ushort pc = Cpu.PC;
        if (Cpu.Jammed)
            return $"CPU halted: ${Memory.Peek(pc):X2} at ${pc:X4} is not a documented 6510 opcode. Press Reset.";
        if (StopOnBrk && Memory.Peek(pc) == 0x00)
            return $"Program ended: BRK at ${pc:X4}. Press Reset to run again (or untick 'Stop at BRK').";
        if (!ignoreBreakpoints && (breakpoints ?? BreakpointAddresses()).Contains(pc))
            return $"Breakpoint at line {Program?.AddressToLine[pc]} (${pc:X4}).";
        return null;
    }

    private HashSet<ushort> BreakpointAddresses()
    {
        var set = new HashSet<ushort>();
        if (Program is null) return set;
        foreach (int line in BreakpointLinesProvider())
        {
            if (Program.LineToAddress.TryGetValue(line, out ushort addr) && Program.AddressToLine.ContainsKey(addr))
                set.Add(addr);
        }
        return set;
    }

    private void TakeSnapshot() => _before = new Snapshot(Cpu.A, Cpu.X, Cpu.Y, Cpu.SP, Cpu.PC, Cpu.P);

    /// <summary>Copies the machine state into the bindable items.</summary>
    private void Refresh()
    {
        Registers[0].Update(Cpu.A, _before.A);
        Registers[1].Update(Cpu.X, _before.X);
        Registers[2].Update(Cpu.Y, _before.Y);
        Registers[3].Update(Cpu.SP, _before.SP);
        Registers[4].Update(Cpu.PC, _before.PC);
        foreach (var flag in Flags) flag.Update(Cpu.P, _before.P);
        OnPropertyChanged(nameof(StatusRegisterHex));

        LastChanged = new HashSet<ushort>(Memory.ChangedAddresses);
        Memory.ClearChanges();

        foreach (var entry in Stack)
            entry.Update(Memory.Peek(entry.Address), Cpu.SP, LastChanged.Contains(entry.Address));
        int used = 0xFF - Cpu.SP;
        StackSummary = $"SP = ${Cpu.SP:X2} → next push to ${0x0100 + Cpu.SP:X4}, {used} byte(s) on the stack";

        var next = Disassembler.Disassemble(Memory.Peek, Cpu.PC);
        CurrentInstructionLength = next.Length;
        string bytes = string.Join(" ", Enumerable.Range(0, next.Length).Select(i => $"{Memory.Peek((ushort)(Cpu.PC + i)):X2}"));
        NextInstruction = $"Next: ${Cpu.PC:X4}   {bytes,-8}   {next.Text}";
        Counters = $"Cycles: {Cpu.Cycles:N0}    Instructions: {Cpu.InstructionCount:N0}";

        CurrentLine = Program is not null && Program.AddressToLine.TryGetValue(Cpu.PC, out int line) ? line : null;

        Refreshed?.Invoke();
        CommandManager.InvalidateRequerySuggested();
    }
}
