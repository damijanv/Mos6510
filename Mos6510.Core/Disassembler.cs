namespace Mos6510.Core;

public readonly record struct DisassembledInstruction(ushort Address, int Length, string Text, OpcodeInfo? Opcode);

public static class Disassembler
{
    /// <summary>Disassembles the instruction at <paramref name="address"/>. Undocumented opcodes become ".byte $xx".</summary>
    public static DisassembledInstruction Disassemble(Func<ushort, byte> peek, ushort address)
    {
        byte code = peek(address);
        var op = OpcodeTable.Get(code);
        if (op is null)
            return new(address, 1, $".byte ${code:X2}", null);

        byte b1 = peek((ushort)(address + 1));
        byte b2 = peek((ushort)(address + 2));
        int word = b1 | (b2 << 8);

        string operand = op.Mode switch
        {
            AddressingMode.Implied => "",
            AddressingMode.Accumulator => "A",
            AddressingMode.Immediate => $"#${b1:X2}",
            AddressingMode.ZeroPage => $"${b1:X2}",
            AddressingMode.ZeroPageX => $"${b1:X2},X",
            AddressingMode.ZeroPageY => $"${b1:X2},Y",
            AddressingMode.Absolute => $"${word:X4}",
            AddressingMode.AbsoluteX => $"${word:X4},X",
            AddressingMode.AbsoluteY => $"${word:X4},Y",
            AddressingMode.Indirect => $"(${word:X4})",
            AddressingMode.IndexedIndirect => $"(${b1:X2},X)",
            AddressingMode.IndirectIndexed => $"(${b1:X2}),Y",
            AddressingMode.Relative => $"${(ushort)(address + 2 + (sbyte)b1):X4}",
            _ => "?",
        };

        string text = operand.Length == 0 ? op.Mnemonic : $"{op.Mnemonic} {operand}";
        return new(address, op.Length, text, op);
    }
}
