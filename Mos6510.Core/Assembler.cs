using System.Text;
using System.Text.RegularExpressions;

namespace Mos6510.Core;

public sealed record AssemblerError(int Line, string Message)
{
    public override string ToString() => $"Line {Line}: {Message}";
}

/// <summary>One source line that produced bytes.</summary>
public sealed record AssembledLine(int Line, ushort Address, byte[] Bytes, bool IsInstruction);

public sealed class AssemblyResult
{
    private readonly bool[] _written = new bool[0x10000];

    internal AssemblyResult(List<AssembledLine> lines, List<AssemblerError> errors, Dictionary<string, int> symbols, ushort start)
    {
        Lines = lines;
        Errors = errors;
        Symbols = symbols;
        StartAddress = start;

        var addressToLine = new Dictionary<ushort, int>();
        var lineToAddress = new Dictionary<int, ushort>();
        foreach (var line in lines)
        {
            if (line.IsInstruction) addressToLine[line.Address] = line.Line;
            lineToAddress.TryAdd(line.Line, line.Address);
            for (int i = 0; i < line.Bytes.Length; i++)
                _written[(ushort)(line.Address + i)] = true;
        }
        AddressToLine = addressToLine;
        LineToAddress = lineToAddress;
    }

    public IReadOnlyList<AssembledLine> Lines { get; }
    public IReadOnlyList<AssemblerError> Errors { get; }
    public bool Success => Errors.Count == 0;

    /// <summary>Labels and constants (names are case-insensitive).</summary>
    public IReadOnlyDictionary<string, int> Symbols { get; }

    /// <summary>Address of the label "start" if there is one, otherwise of the first instruction.</summary>
    public ushort StartAddress { get; }

    /// <summary>Start address of each instruction → 1-based source line.</summary>
    public IReadOnlyDictionary<ushort, int> AddressToLine { get; }

    /// <summary>1-based source line → address of its first byte.</summary>
    public IReadOnlyDictionary<int, ushort> LineToAddress { get; }

    /// <summary>True if the program puts a byte at this address.</summary>
    public bool Writes(ushort address) => _written[address];

    public int ByteCount => Lines.Sum(l => l.Bytes.Length);

    public void LoadInto(Memory memory)
    {
        foreach (var line in Lines)
            memory.Load(line.Address, line.Bytes);
    }
}

/// <summary>
/// Two-pass 6502/6510 assembler.
/// <list type="bullet">
/// <item>Labels: <c>loop:</c>, or a name in column 1 without a colon.</item>
/// <item>Constants: <c>NAME = expr</c> or <c>NAME .equ expr</c>.</item>
/// <item>Directives: <c>*= expr</c>, <c>.org</c>, <c>.byte</c>/<c>.db</c>, <c>.word</c>/<c>.dw</c>, <c>.text</c> (ASCII), <c>.scr</c> (C64 screen codes, upper case), <c>.scrl</c> (screen codes, lower/upper case), <c>.fill count[,value]</c>.</item>
/// <item>Numbers: <c>$FF</c>, <c>0xFF</c>, <c>%1010</c>, <c>255</c>, <c>'A'</c>; <c>*</c> is the current address.</item>
/// <item>Expressions: + - * /, unary - &lt; (low byte) &gt; (high byte), grouping with [ ] or ( ).</item>
/// <item>A hex literal with 3-4 digits (<c>$0012</c>) forces absolute addressing.</item>
/// </list>
/// </summary>
public sealed class Assembler
{
    public ushort DefaultOrigin { get; set; } = 0x1000;

    private const string Name = @"[A-Za-z_.@][A-Za-z0-9_.@]*";
    private static readonly Regex ConstantRegex = new($@"^({Name})\s*(?:=|\.?equ\b)\s*(.*)$", RegexOptions.IgnoreCase);
    private static readonly Regex OrgRegex = new(@"^\*\s*=\s*(.*)$");
    private static readonly Regex LabelRegex = new($@"^({Name}):\s*(.*)$");
    private static readonly Regex IndexedIndirectRegex = new(@"^\(\s*(.+?)\s*,\s*[xX]\s*\)$");
    private static readonly Regex IndirectIndexedRegex = new(@"^\(\s*(.+)\s*\)\s*,\s*[yY]$");
    private static readonly Regex IndirectRegex = new(@"^\(\s*(.+)\s*\)$");
    private static readonly Regex IndexedRegex = new(@"^(.+?)\s*,\s*([xXyY])$");
    private static readonly Regex LongHexRegex = new(@"^\$[0-9a-fA-F]{3,4}$");

    private enum Kind { Empty, Instruction, Org, Byte, Word, Fill, Constant }

    private enum TextEncoding { Ascii, ScreenCodes, ScreenCodesMixedCase }

    private sealed class Statement
    {
        public int Line;
        public string? Label;
        public Kind Kind;
        public string Mnemonic = "";
        public string Operand = "";
        public string Expr = "";
        public AddressingMode Mode;
        public List<string> Args = new();
        public ushort Address;
        public int Size;
        public bool Failed;
        public TextEncoding Encoding;
    }

    private List<AssemblerError> _errors = new();
    private Dictionary<string, int> _symbols = new(StringComparer.OrdinalIgnoreCase);

    public AssemblyResult Assemble(string source)
    {
        _errors = new List<AssemblerError>();
        _symbols = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        var statements = new List<Statement>();
        var rawLines = source.Replace("\r\n", "\n").Split('\n');
        for (int i = 0; i < rawLines.Length; i++)
        {
            var st = Parse(rawLines[i], i + 1);
            if (st is not null) statements.Add(st);
        }

        Pass1(statements);
        var lines = Pass2(statements);

        ushort start = _symbols.TryGetValue("start", out int s)
            ? (ushort)s
            : lines.FirstOrDefault(l => l.IsInstruction)?.Address ?? DefaultOrigin;

        _errors.Sort((a, b) => a.Line.CompareTo(b.Line));
        return new AssemblyResult(lines, _errors, _symbols, start);
    }

    // ---------------- Parsing ----------------

    private Statement? Parse(string raw, int lineNo)
    {
        string text = StripComment(raw).TrimEnd();
        if (text.Trim().Length == 0) return null;

        var st = new Statement { Line = lineNo };
        bool column1 = !char.IsWhiteSpace(text[0]);
        text = text.Trim();

        Match m;
        if ((m = OrgRegex.Match(text)).Success)
        {
            st.Kind = Kind.Org;
            st.Expr = m.Groups[1].Value;
            return st;
        }

        if ((m = ConstantRegex.Match(text)).Success && !OpcodeTable.IsMnemonic(m.Groups[1].Value))
        {
            st.Kind = Kind.Constant;
            st.Label = m.Groups[1].Value;
            st.Expr = m.Groups[2].Value;
            return st;
        }

        if ((m = LabelRegex.Match(text)).Success)
        {
            st.Label = m.Groups[1].Value;
            text = m.Groups[2].Value.Trim();
        }
        else if (column1)
        {
            string first = FirstWord(text);
            if (!OpcodeTable.IsMnemonic(first) && !first.StartsWith('.') && Regex.IsMatch(first, $"^{Name}$"))
            {
                st.Label = first;
                text = text[first.Length..].Trim();
            }
        }

        if (text.Length == 0) return st; // label only

        if ((m = OrgRegex.Match(text)).Success)
        {
            st.Kind = Kind.Org;
            st.Expr = m.Groups[1].Value;
            return st;
        }

        string word = FirstWord(text);
        string rest = text[word.Length..].Trim();

        if (word.StartsWith('.'))
        {
            switch (word.ToLowerInvariant())
            {
                case ".org":
                    st.Kind = Kind.Org;
                    st.Expr = rest;
                    break;
                case ".byte": case ".db": case ".text": case ".ascii":
                    st.Kind = Kind.Byte;
                    st.Args = SplitArgs(rest);
                    break;
                case ".scr": case ".screen":
                    st.Kind = Kind.Byte;
                    st.Encoding = TextEncoding.ScreenCodes;
                    st.Args = SplitArgs(rest);
                    break;
                case ".scrl":
                    st.Kind = Kind.Byte;
                    st.Encoding = TextEncoding.ScreenCodesMixedCase;
                    st.Args = SplitArgs(rest);
                    break;
                case ".word": case ".dw":
                    st.Kind = Kind.Word;
                    st.Args = SplitArgs(rest);
                    break;
                case ".fill": case ".res":
                    st.Kind = Kind.Fill;
                    st.Args = SplitArgs(rest);
                    break;
                default:
                    Error(lineNo, $"Unknown directive '{word}'.");
                    return null;
            }
            if (st.Kind != Kind.Org && st.Args.Count == 0)
            {
                Error(lineNo, $"{word} needs at least one value.");
                return null;
            }
            return st;
        }

        if (!OpcodeTable.IsMnemonic(word))
        {
            Error(lineNo, $"Unknown instruction '{word}'.");
            return null;
        }

        st.Kind = Kind.Instruction;
        st.Mnemonic = word.ToUpperInvariant();
        st.Operand = rest;
        return st;
    }

    private static string FirstWord(string text)
    {
        int i = 0;
        while (i < text.Length && !char.IsWhiteSpace(text[i])) i++;
        return text[..i];
    }

    private static string StripComment(string line)
    {
        char quote = '\0';
        for (int i = 0; i < line.Length; i++)
        {
            char c = line[i];
            if (quote != '\0')
            {
                if (c == quote) quote = '\0';
            }
            else if (c == '"') quote = c;
            else if (c == '\'' && i + 2 < line.Length && line[i + 2] == '\'') i += 2; // char literal like ';'
            else if (c == ';') return line[..i];
        }
        return line;
    }

    private static List<string> SplitArgs(string text)
    {
        var args = new List<string>();
        var current = new StringBuilder();
        bool inString = false;
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (c == '"') inString = !inString;
            if (c == '\'' && !inString && i + 2 < text.Length && text[i + 2] == '\'')
            {
                current.Append(text, i, 3);
                i += 2;
                continue;
            }
            if (c == ',' && !inString)
            {
                args.Add(current.ToString().Trim());
                current.Clear();
                continue;
            }
            current.Append(c);
        }
        if (current.ToString().Trim().Length > 0 || args.Count > 0)
            args.Add(current.ToString().Trim());
        return args;
    }

    private static bool IsString(string arg) => arg.Length >= 2 && arg[0] == '"' && arg[^1] == '"';

    // ---------------- Pass 1: addresses and symbols ----------------

    private void Pass1(List<Statement> statements)
    {
        int pc = DefaultOrigin;
        var deferred = new List<Statement>();

        foreach (var st in statements)
        {
            st.Address = (ushort)pc;

            if (st.Kind == Kind.Constant)
            {
                var r = Evaluate(st.Expr, pc);
                if (r.Error is not null) { Fail(st, r.Error); continue; }
                if (r.Resolved) Define(st, st.Label!, r.Value);
                else deferred.Add(st);
                continue;
            }

            if (st.Label is not null) Define(st, st.Label, pc);

            switch (st.Kind)
            {
                case Kind.Org:
                {
                    var r = Evaluate(st.Expr, pc);
                    if (r.Error is not null) { Fail(st, r.Error); break; }
                    if (!r.Resolved) { Fail(st, $"Origin must not use symbols defined later ('{r.Unresolved}')."); break; }
                    if (r.Value is < 0 or > 0xFFFF) { Fail(st, $"Origin ${r.Value:X} is outside $0000-$FFFF."); break; }
                    pc = r.Value;
                    st.Address = (ushort)pc;
                    break;
                }
                case Kind.Instruction:
                    st.Size = ChooseMode(st, pc);
                    break;
                case Kind.Byte:
                    st.Size = st.Args.Sum(a => IsString(a) ? a.Length - 2 : 1);
                    break;
                case Kind.Word:
                    st.Size = st.Args.Count * 2;
                    break;
                case Kind.Fill:
                {
                    var r = Evaluate(st.Args[0], pc);
                    if (r.Error is not null) { Fail(st, r.Error); break; }
                    if (!r.Resolved) { Fail(st, ".fill count must not use symbols defined later."); break; }
                    if (r.Value is < 0 or > 0x10000) { Fail(st, ".fill count out of range."); break; }
                    st.Size = r.Value;
                    break;
                }
            }

            pc += st.Size;
            if (pc > 0x10000)
            {
                Fail(st, "Program runs past $FFFF.");
                pc &= 0xFFFF;
            }
        }

        // Constants that referred to later labels.
        bool progress = true;
        while (deferred.Count > 0 && progress)
        {
            progress = false;
            foreach (var st in deferred.ToList())
            {
                var r = Evaluate(st.Expr, st.Address);
                if (!r.Resolved) continue;
                Define(st, st.Label!, r.Value);
                deferred.Remove(st);
                progress = true;
            }
        }
        foreach (var st in deferred)
            Fail(st, $"Undefined symbol '{Evaluate(st.Expr, st.Address).Unresolved}'.");
    }

    /// <summary>Picks the addressing mode and returns the instruction size.</summary>
    private int ChooseMode(Statement st, int pc)
    {
        string mn = st.Mnemonic;
        string opnd = st.Operand;
        Match m;

        if (opnd.Length == 0)
        {
            if (OpcodeTable.HasMode(mn, AddressingMode.Implied)) return Set(st, AddressingMode.Implied, "");
            if (OpcodeTable.HasMode(mn, AddressingMode.Accumulator)) return Set(st, AddressingMode.Accumulator, "");
            Fail(st, $"{mn} needs an operand.");
            return 0;
        }

        if (OpcodeTable.HasMode(mn, AddressingMode.Implied))
        {
            Fail(st, $"{mn} takes no operand.");
            return 1;
        }

        if (opnd.Equals("A", StringComparison.OrdinalIgnoreCase) && OpcodeTable.HasMode(mn, AddressingMode.Accumulator))
            return Set(st, AddressingMode.Accumulator, "");

        if (opnd.StartsWith('#'))
            return Require(st, AddressingMode.Immediate, opnd[1..], "immediate (#)");

        if (OpcodeTable.HasMode(mn, AddressingMode.Relative))
            return Set(st, AddressingMode.Relative, opnd);

        if ((m = IndexedIndirectRegex.Match(opnd)).Success)
            return Require(st, AddressingMode.IndexedIndirect, m.Groups[1].Value, "(zp,X)");

        if ((m = IndirectIndexedRegex.Match(opnd)).Success)
            return Require(st, AddressingMode.IndirectIndexed, m.Groups[1].Value, "(zp),Y");

        if (mn == "JMP" && (m = IndirectRegex.Match(opnd)).Success)
            return Set(st, AddressingMode.Indirect, m.Groups[1].Value);

        if ((m = IndexedRegex.Match(opnd)).Success)
        {
            bool isX = char.ToUpperInvariant(m.Groups[2].Value[0]) == 'X';
            return ZeroPageOrAbsolute(st, m.Groups[1].Value, pc,
                isX ? AddressingMode.ZeroPageX : AddressingMode.ZeroPageY,
                isX ? AddressingMode.AbsoluteX : AddressingMode.AbsoluteY,
                isX ? ",X" : ",Y");
        }

        return ZeroPageOrAbsolute(st, opnd, pc, AddressingMode.ZeroPage, AddressingMode.Absolute, "");
    }

    private int ZeroPageOrAbsolute(Statement st, string expr, int pc, AddressingMode zpMode, AddressingMode absMode, string suffix)
    {
        bool hasZp = OpcodeTable.HasMode(st.Mnemonic, zpMode);
        bool hasAbs = OpcodeTable.HasMode(st.Mnemonic, absMode);
        if (!hasZp && !hasAbs)
        {
            Fail(st, suffix.Length == 0
                ? $"{st.Mnemonic} does not take an address operand."
                : $"{st.Mnemonic} does not support indexing with {suffix[1..]}.");
            return 1;
        }

        var r = Evaluate(expr, pc);
        if (r.Error is not null) { Fail(st, r.Error); return 1; }

        bool forceAbsolute = LongHexRegex.IsMatch(expr.Trim());
        bool fitsZp = r.Resolved && r.Value is >= 0 and <= 0xFF;
        bool useZp = hasZp && (!hasAbs || (fitsZp && !forceAbsolute));
        return Set(st, useZp ? zpMode : absMode, expr);
    }

    private int Require(Statement st, AddressingMode mode, string expr, string modeName)
    {
        if (!OpcodeTable.HasMode(st.Mnemonic, mode))
        {
            Fail(st, $"{st.Mnemonic} does not support {modeName} addressing.");
            return 1;
        }
        return Set(st, mode, expr);
    }

    private static int Set(Statement st, AddressingMode mode, string expr)
    {
        st.Mode = mode;
        st.Expr = expr.Trim();
        return 1 + OpcodeTable.OperandLength(mode);
    }

    // ---------------- Pass 2: bytes ----------------

    private List<AssembledLine> Pass2(List<Statement> statements)
    {
        var lines = new List<AssembledLine>();
        foreach (var st in statements)
        {
            if (st.Failed || st.Size == 0) continue;
            byte[]? bytes = st.Kind switch
            {
                Kind.Instruction => EncodeInstruction(st),
                Kind.Byte => EncodeBytes(st),
                Kind.Word => EncodeWords(st),
                Kind.Fill => EncodeFill(st),
                _ => null,
            };
            if (bytes is not null)
                lines.Add(new AssembledLine(st.Line, st.Address, bytes, st.Kind == Kind.Instruction));
        }
        return lines;
    }

    private byte[]? EncodeInstruction(Statement st)
    {
        if (!OpcodeTable.TryFind(st.Mnemonic, st.Mode, out var op)) return null;
        var bytes = new byte[op.Length];
        bytes[0] = op.Code;
        if (op.Length == 1) return bytes;

        if (!TryFinal(st, st.Expr, out int value)) return null;

        switch (st.Mode)
        {
            case AddressingMode.Relative:
            {
                int offset = value - (st.Address + 2);
                if (offset is < -128 or > 127)
                {
                    Error(st.Line, $"Branch target is {offset} bytes away; {st.Mnemonic} reaches only -128..+127.");
                    return null;
                }
                bytes[1] = (byte)offset;
                break;
            }
            case AddressingMode.Immediate:
                if (value is < -128 or > 255)
                {
                    Error(st.Line, $"Immediate value {value} does not fit in a byte.");
                    return null;
                }
                bytes[1] = (byte)value;
                break;
            case AddressingMode.ZeroPage or AddressingMode.ZeroPageX or AddressingMode.ZeroPageY
                or AddressingMode.IndexedIndirect or AddressingMode.IndirectIndexed:
                if (value is < 0 or > 0xFF)
                {
                    Error(st.Line, $"Address ${value:X} must be in the zero page ($00-$FF) for this instruction.");
                    return null;
                }
                bytes[1] = (byte)value;
                break;
            default:
                if (value is < 0 or > 0xFFFF)
                {
                    Error(st.Line, $"Address {value} is outside $0000-$FFFF.");
                    return null;
                }
                bytes[1] = (byte)value;
                bytes[2] = (byte)(value >> 8);
                break;
        }
        return bytes;
    }

    private byte[]? EncodeBytes(Statement st)
    {
        var bytes = new List<byte>();
        foreach (var arg in st.Args)
        {
            if (IsString(arg))
            {
                foreach (char c in arg[1..^1])
                    bytes.Add(st.Encoding switch
                    {
                        TextEncoding.ScreenCodes => CharacterRom.ToScreenCode(c),
                        TextEncoding.ScreenCodesMixedCase => CharacterRom.ToScreenCode(c, mixedCase: true),
                        _ => (byte)c,
                    });
                continue;
            }
            if (!TryFinal(st, arg, out int v, st.Address + bytes.Count)) return null;
            if (v is < -128 or > 255) { Error(st.Line, $"Value {v} does not fit in a byte."); return null; }
            bytes.Add((byte)v);
        }
        return bytes.ToArray();
    }

    private byte[]? EncodeWords(Statement st)
    {
        var bytes = new List<byte>();
        foreach (var arg in st.Args)
        {
            if (!TryFinal(st, arg, out int v, st.Address + bytes.Count)) return null;
            if (v is < -32768 or > 0xFFFF) { Error(st.Line, $"Value {v} does not fit in a word."); return null; }
            bytes.Add((byte)v);
            bytes.Add((byte)(v >> 8));
        }
        return bytes.ToArray();
    }

    private byte[]? EncodeFill(Statement st)
    {
        int value = 0;
        if (st.Args.Count > 1 && !TryFinal(st, st.Args[1], out value)) return null;
        var bytes = new byte[st.Size];
        Array.Fill(bytes, (byte)value);
        return bytes;
    }

    private bool TryFinal(Statement st, string expr, out int value, int? pc = null)
    {
        var r = Evaluate(expr, pc ?? st.Address);
        value = r.Value;
        if (r.Error is not null) { Error(st.Line, r.Error); return false; }
        if (!r.Resolved) { Error(st.Line, $"Undefined symbol '{r.Unresolved}'."); return false; }
        return true;
    }

    // ---------------- Helpers ----------------

    private void Define(Statement st, string name, int value)
    {
        if (OpcodeTable.IsMnemonic(name) || name.Equals("A", StringComparison.OrdinalIgnoreCase)
            || name.Equals("X", StringComparison.OrdinalIgnoreCase) || name.Equals("Y", StringComparison.OrdinalIgnoreCase))
        {
            Fail(st, $"'{name}' is reserved and cannot be used as a name.");
            return;
        }
        if (!_symbols.TryAdd(name, value))
            Fail(st, $"'{name}' is already defined.");
    }

    private void Fail(Statement st, string message)
    {
        st.Failed = true;
        Error(st.Line, message);
    }

    private void Error(int line, string message) => _errors.Add(new AssemblerError(line, message));

    private ExpressionEvaluator.Result Evaluate(string expr, int pc) =>
        ExpressionEvaluator.Evaluate(expr, pc, name => _symbols.TryGetValue(name, out int v) ? v : null);
}

/// <summary>Evaluates assembler expressions. Unknown symbols are reported as unresolved, not as errors.</summary>
public static class ExpressionEvaluator
{
    public readonly record struct Result(int Value, bool Resolved, string? Unresolved, string? Error);

    public static Result Evaluate(string text, int pc, Func<string, int?> lookup)
    {
        var p = new Parser(text, pc, lookup);
        try
        {
            if (text.Trim().Length == 0) return new Result(0, false, null, "Missing value.");
            int value = p.ParseExpression();
            p.SkipSpace();
            if (!p.AtEnd) return new Result(0, false, null, $"Unexpected '{p.Rest}' in '{text.Trim()}'.");
            return new Result(value, p.Unresolved is null, p.Unresolved, null);
        }
        catch (FormatException ex)
        {
            return new Result(0, false, null, ex.Message);
        }
    }

    private sealed class Parser(string text, int pc, Func<string, int?> lookup)
    {
        private int _i;
        public string? Unresolved;

        public bool AtEnd => _i >= text.Length;
        public string Rest => text[_i..];
        private char Peek => _i < text.Length ? text[_i] : '\0';

        public void SkipSpace()
        {
            while (_i < text.Length && char.IsWhiteSpace(text[_i])) _i++;
        }

        public int ParseExpression()
        {
            int value = ParseTerm();
            while (true)
            {
                SkipSpace();
                if (Peek == '+') { _i++; value += ParseTerm(); }
                else if (Peek == '-') { _i++; value -= ParseTerm(); }
                else return value;
            }
        }

        private int ParseTerm()
        {
            int value = ParseUnary();
            while (true)
            {
                SkipSpace();
                if (Peek == '*') { _i++; value *= ParseUnary(); }
                else if (Peek == '/')
                {
                    _i++;
                    int d = ParseUnary();
                    if (d == 0)
                    {
                        if (Unresolved is null) throw new FormatException("Division by zero.");
                        value = 0;
                    }
                    else value /= d;
                }
                else return value;
            }
        }

        private int ParseUnary()
        {
            SkipSpace();
            switch (Peek)
            {
                case '<': _i++; return ParseUnary() & 0xFF;
                case '>': _i++; return (ParseUnary() >> 8) & 0xFF;
                case '-': _i++; return -ParseUnary();
                case '+': _i++; return ParseUnary();
                default: return ParsePrimary();
            }
        }

        private int ParsePrimary()
        {
            SkipSpace();
            char c = Peek;

            if (c is '(' or '[')
            {
                char close = c == '(' ? ')' : ']';
                _i++;
                int v = ParseExpression();
                SkipSpace();
                if (Peek != close) throw new FormatException($"Missing '{close}'.");
                _i++;
                return v;
            }
            if (c == '$') { _i++; return ParseDigits(16, "hex"); }
            if (c == '%') { _i++; return ParseDigits(2, "binary"); }
            if (c == '0' && _i + 1 < text.Length && (text[_i + 1] is 'x' or 'X')) { _i += 2; return ParseDigits(16, "hex"); }
            if (char.IsDigit(c)) return ParseDigits(10, "decimal");
            if (c == '\'')
            {
                if (_i + 2 >= text.Length || text[_i + 2] != '\'') throw new FormatException("Character literal must look like 'A'.");
                int v = text[_i + 1];
                _i += 3;
                return v;
            }
            if (c == '*') { _i++; return pc; }
            if (char.IsLetter(c) || c is '_' or '.' or '@')
            {
                int start = _i;
                while (_i < text.Length && (char.IsLetterOrDigit(text[_i]) || text[_i] is '_' or '.' or '@')) _i++;
                string name = text[start.._i];
                int? value = lookup(name);
                if (value is null)
                {
                    Unresolved ??= name;
                    return 0;
                }
                return value.Value;
            }
            throw new FormatException(c == '\0' ? "Missing value." : $"Unexpected '{c}'.");
        }

        private int ParseDigits(int radix, string kind)
        {
            int start = _i;
            long value = 0;
            while (_i < text.Length)
            {
                int d = HexValue(text[_i]);
                if (d < 0 || d >= radix) break;
                value = value * radix + d;
                if (value > 0xFFFFFF) throw new FormatException("Number too large.");
                _i++;
            }
            if (_i == start) throw new FormatException($"Expected a {kind} number.");
            if (_i < text.Length && (char.IsLetterOrDigit(text[_i]))) throw new FormatException($"Invalid {kind} number '{text[start..(_i + 1)]}'.");
            return (int)value;
        }

        private static int HexValue(char c) => c switch
        {
            >= '0' and <= '9' => c - '0',
            >= 'a' and <= 'f' => c - 'a' + 10,
            >= 'A' and <= 'F' => c - 'A' + 10,
            _ => -1,
        };
    }
}
