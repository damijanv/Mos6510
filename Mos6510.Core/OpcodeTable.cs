namespace Mos6510.Core;

/// <summary>The 13 addressing modes of the 6502/6510.</summary>
public enum AddressingMode
{
    Implied,
    Accumulator,
    Immediate,
    ZeroPage,
    ZeroPageX,
    ZeroPageY,
    Absolute,
    AbsoluteX,
    AbsoluteY,
    Indirect,
    IndexedIndirect, // (zp,X)
    IndirectIndexed, // (zp),Y
    Relative,
}

/// <summary>Static description of one opcode.</summary>
/// <param name="PageCrossPenalty">True when crossing a page while indexing costs one extra cycle.</param>
public sealed record OpcodeInfo(byte Code, string Mnemonic, AddressingMode Mode, int Cycles, bool PageCrossPenalty)
{
    public int Length => 1 + OpcodeTable.OperandLength(Mode);
}

/// <summary>
/// The 151 documented opcodes of the NMOS 6510. Used by the CPU, the assembler and the disassembler.
/// Format of each line: opcode mnemonic mode cycles ('+' = extra cycle on page crossing).
/// </summary>
public static class OpcodeTable
{
    private const string Definitions = """
        69 ADC imm 2
        65 ADC zp  3
        75 ADC zpx 4
        6D ADC abs 4
        7D ADC abx 4+
        79 ADC aby 4+
        61 ADC izx 6
        71 ADC izy 5+
        29 AND imm 2
        25 AND zp  3
        35 AND zpx 4
        2D AND abs 4
        3D AND abx 4+
        39 AND aby 4+
        21 AND izx 6
        31 AND izy 5+
        0A ASL acc 2
        06 ASL zp  5
        16 ASL zpx 6
        0E ASL abs 6
        1E ASL abx 7
        90 BCC rel 2
        B0 BCS rel 2
        F0 BEQ rel 2
        30 BMI rel 2
        D0 BNE rel 2
        10 BPL rel 2
        50 BVC rel 2
        70 BVS rel 2
        24 BIT zp  3
        2C BIT abs 4
        00 BRK imp 7
        18 CLC imp 2
        D8 CLD imp 2
        58 CLI imp 2
        B8 CLV imp 2
        C9 CMP imm 2
        C5 CMP zp  3
        D5 CMP zpx 4
        CD CMP abs 4
        DD CMP abx 4+
        D9 CMP aby 4+
        C1 CMP izx 6
        D1 CMP izy 5+
        E0 CPX imm 2
        E4 CPX zp  3
        EC CPX abs 4
        C0 CPY imm 2
        C4 CPY zp  3
        CC CPY abs 4
        C6 DEC zp  5
        D6 DEC zpx 6
        CE DEC abs 6
        DE DEC abx 7
        CA DEX imp 2
        88 DEY imp 2
        49 EOR imm 2
        45 EOR zp  3
        55 EOR zpx 4
        4D EOR abs 4
        5D EOR abx 4+
        59 EOR aby 4+
        41 EOR izx 6
        51 EOR izy 5+
        E6 INC zp  5
        F6 INC zpx 6
        EE INC abs 6
        FE INC abx 7
        E8 INX imp 2
        C8 INY imp 2
        4C JMP abs 3
        6C JMP ind 5
        20 JSR abs 6
        A9 LDA imm 2
        A5 LDA zp  3
        B5 LDA zpx 4
        AD LDA abs 4
        BD LDA abx 4+
        B9 LDA aby 4+
        A1 LDA izx 6
        B1 LDA izy 5+
        A2 LDX imm 2
        A6 LDX zp  3
        B6 LDX zpy 4
        AE LDX abs 4
        BE LDX aby 4+
        A0 LDY imm 2
        A4 LDY zp  3
        B4 LDY zpx 4
        AC LDY abs 4
        BC LDY abx 4+
        4A LSR acc 2
        46 LSR zp  5
        56 LSR zpx 6
        4E LSR abs 6
        5E LSR abx 7
        EA NOP imp 2
        09 ORA imm 2
        05 ORA zp  3
        15 ORA zpx 4
        0D ORA abs 4
        1D ORA abx 4+
        19 ORA aby 4+
        01 ORA izx 6
        11 ORA izy 5+
        48 PHA imp 3
        08 PHP imp 3
        68 PLA imp 4
        28 PLP imp 4
        2A ROL acc 2
        26 ROL zp  5
        36 ROL zpx 6
        2E ROL abs 6
        3E ROL abx 7
        6A ROR acc 2
        66 ROR zp  5
        76 ROR zpx 6
        6E ROR abs 6
        7E ROR abx 7
        40 RTI imp 6
        60 RTS imp 6
        E9 SBC imm 2
        E5 SBC zp  3
        F5 SBC zpx 4
        ED SBC abs 4
        FD SBC abx 4+
        F9 SBC aby 4+
        E1 SBC izx 6
        F1 SBC izy 5+
        38 SEC imp 2
        F8 SED imp 2
        78 SEI imp 2
        85 STA zp  3
        95 STA zpx 4
        8D STA abs 4
        9D STA abx 5
        99 STA aby 5
        81 STA izx 6
        91 STA izy 6
        86 STX zp  3
        96 STX zpy 4
        8E STX abs 4
        84 STY zp  3
        94 STY zpx 4
        8C STY abs 4
        AA TAX imp 2
        A8 TAY imp 2
        BA TSX imp 2
        8A TXA imp 2
        9A TXS imp 2
        98 TYA imp 2
        """;

    private static readonly OpcodeInfo?[] ByCode = new OpcodeInfo?[256];
    private static readonly Dictionary<(string, AddressingMode), OpcodeInfo> ByMnemonicAndMode = new();
    private static readonly HashSet<string> MnemonicSet = new(StringComparer.OrdinalIgnoreCase);

    static OpcodeTable()
    {
        foreach (var raw in Definitions.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var parts = raw.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            byte code = Convert.ToByte(parts[0], 16);
            string mnemonic = parts[1];
            var mode = parts[2] switch
            {
                "imp" => AddressingMode.Implied,
                "acc" => AddressingMode.Accumulator,
                "imm" => AddressingMode.Immediate,
                "zp" => AddressingMode.ZeroPage,
                "zpx" => AddressingMode.ZeroPageX,
                "zpy" => AddressingMode.ZeroPageY,
                "abs" => AddressingMode.Absolute,
                "abx" => AddressingMode.AbsoluteX,
                "aby" => AddressingMode.AbsoluteY,
                "ind" => AddressingMode.Indirect,
                "izx" => AddressingMode.IndexedIndirect,
                "izy" => AddressingMode.IndirectIndexed,
                "rel" => AddressingMode.Relative,
                _ => throw new InvalidOperationException($"Bad mode in opcode table: {raw}"),
            };
            bool penalty = parts[3].EndsWith('+');
            int cycles = int.Parse(parts[3].TrimEnd('+'));

            var info = new OpcodeInfo(code, mnemonic, mode, cycles, penalty);
            ByCode[code] = info;
            ByMnemonicAndMode[(mnemonic, mode)] = info;
            MnemonicSet.Add(mnemonic);
        }
    }

    /// <summary>All documented opcodes.</summary>
    public static IEnumerable<OpcodeInfo> All => ByCode.Where(o => o is not null)!;

    /// <summary>All mnemonics (upper case), e.g. "LDA".</summary>
    public static IEnumerable<string> Mnemonics => MnemonicSet.Order();

    /// <summary>Returns the opcode description, or null for an undocumented opcode.</summary>
    public static OpcodeInfo? Get(byte code) => ByCode[code];

    public static bool IsMnemonic(string text) => MnemonicSet.Contains(text);

    public static bool TryFind(string mnemonic, AddressingMode mode, out OpcodeInfo info)
    {
        if (ByMnemonicAndMode.TryGetValue((mnemonic.ToUpperInvariant(), mode), out var found))
        {
            info = found;
            return true;
        }
        info = null!;
        return false;
    }

    public static bool HasMode(string mnemonic, AddressingMode mode) =>
        ByMnemonicAndMode.ContainsKey((mnemonic.ToUpperInvariant(), mode));

    public static int OperandLength(AddressingMode mode) => mode switch
    {
        AddressingMode.Implied or AddressingMode.Accumulator => 0,
        AddressingMode.Absolute or AddressingMode.AbsoluteX or AddressingMode.AbsoluteY or AddressingMode.Indirect => 2,
        _ => 1,
    };
}
