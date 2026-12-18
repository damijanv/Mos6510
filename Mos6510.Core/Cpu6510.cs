namespace Mos6510.Core;

/// <summary>
/// Instruction-level emulation of the MOS 6510 (NMOS 6502 core): all documented opcodes,
/// exact cycle counts (including page-crossing and branch penalties), NMOS decimal mode,
/// the JMP ($xxFF) page-wrap bug, and Reset / IRQ / NMI / BRK.
/// An undocumented opcode halts the CPU (<see cref="Jammed"/>).
/// </summary>
public sealed class Cpu6510
{
    public const ushort NmiVector = 0xFFFA;
    public const ushort ResetVector = 0xFFFC;
    public const ushort IrqVector = 0xFFFE;

    private readonly IBus _bus;
    private bool _nmiPending;
    private int _extraCycles;

    public Cpu6510(IBus bus) => _bus = bus;

    // ---- Registers ----
    public byte A { get; set; }
    public byte X { get; set; }
    public byte Y { get; set; }
    public byte SP { get; set; }
    public ushort PC { get; set; }

    // ---- Status flags ----
    public bool C { get; set; } // Carry
    public bool Z { get; set; } // Zero
    public bool I { get; set; } // Interrupt disable
    public bool D { get; set; } // Decimal
    public bool V { get; set; } // Overflow
    public bool N { get; set; } // Negative

    /// <summary>
    /// The status register NV-BDIZC. The B flag only exists in copies pushed to the stack;
    /// reading P here shows bits 5 and 4 set, as PHP would push them.
    /// </summary>
    public byte P
    {
        get => (byte)((N ? 0x80 : 0) | (V ? 0x40 : 0) | 0x30 | (D ? 0x08 : 0) | (I ? 0x04 : 0) | (Z ? 0x02 : 0) | (C ? 0x01 : 0));
        set
        {
            N = (value & 0x80) != 0;
            V = (value & 0x40) != 0;
            D = (value & 0x08) != 0;
            I = (value & 0x04) != 0;
            Z = (value & 0x02) != 0;
            C = (value & 0x01) != 0;
        }
    }

    /// <summary>Clock cycles since the last reset.</summary>
    public long Cycles { get; private set; }

    /// <summary>Instructions executed since the last reset.</summary>
    public long InstructionCount { get; private set; }

    /// <summary>True after the CPU met an undocumented opcode; only <see cref="Reset"/> clears it.</summary>
    public bool Jammed { get; private set; }

    /// <summary>The IRQ input. Level-triggered: while true and I is clear, an interrupt is taken before each instruction.</summary>
    public bool IrqLine { get; set; }

    /// <summary>Requests a non-maskable interrupt (edge-triggered), taken before the next instruction.</summary>
    public void TriggerNmi() => _nmiPending = true;

    /// <summary>Resets the CPU: clears registers, SP = $FD, I set, PC loaded from the reset vector ($FFFC).</summary>
    public void Reset()
    {
        A = X = Y = 0;
        SP = 0xFD;
        P = 0;
        I = true;
        PC = ReadWord(ResetVector);
        Cycles = 0;
        InstructionCount = 0;
        Jammed = false;
        _nmiPending = false;
        IrqLine = false;
    }

    /// <summary>Executes one instruction (or enters a pending interrupt). Returns the cycles used.</summary>
    public int Step()
    {
        if (Jammed) return 0;

        if (_nmiPending)
        {
            _nmiPending = false;
            return EnterInterrupt(NmiVector);
        }
        if (IrqLine && !I)
            return EnterInterrupt(IrqVector);

        byte code = Read(PC);
        var op = OpcodeTable.Get(code);
        if (op is null)
        {
            Jammed = true;
            return 0;
        }

        PC++;
        _extraCycles = 0;
        Execute(op);
        int cycles = op.Cycles + _extraCycles;
        Cycles += cycles;
        InstructionCount++;
        return cycles;
    }

    private int EnterInterrupt(ushort vector)
    {
        PushWord(PC);
        Push((byte)(P & ~0x10)); // B clear for hardware interrupts
        I = true;
        PC = ReadWord(vector);
        Cycles += 7;
        return 7;
    }

    private void Execute(OpcodeInfo op)
    {
        switch (op.Mnemonic)
        {
            // Loads and stores
            case "LDA": A = NZ(ReadOperand(op)); break;
            case "LDX": X = NZ(ReadOperand(op)); break;
            case "LDY": Y = NZ(ReadOperand(op)); break;
            case "STA": Write(OperandAddress(op), A); break;
            case "STX": Write(OperandAddress(op), X); break;
            case "STY": Write(OperandAddress(op), Y); break;

            // Transfers
            case "TAX": X = NZ(A); break;
            case "TAY": Y = NZ(A); break;
            case "TXA": A = NZ(X); break;
            case "TYA": A = NZ(Y); break;
            case "TSX": X = NZ(SP); break;
            case "TXS": SP = X; break;

            // Stack
            case "PHA": Push(A); break;
            case "PHP": Push((byte)(P | 0x30)); break;
            case "PLA": A = NZ(Pull()); break;
            case "PLP": P = Pull(); break;

            // Logic
            case "AND": A = NZ((byte)(A & ReadOperand(op))); break;
            case "ORA": A = NZ((byte)(A | ReadOperand(op))); break;
            case "EOR": A = NZ((byte)(A ^ ReadOperand(op))); break;
            case "BIT":
            {
                byte m = ReadOperand(op);
                Z = (A & m) == 0;
                N = (m & 0x80) != 0;
                V = (m & 0x40) != 0;
                break;
            }

            // Arithmetic
            case "ADC": Adc(ReadOperand(op)); break;
            case "SBC": Sbc(ReadOperand(op)); break;
            case "CMP": Compare(A, ReadOperand(op)); break;
            case "CPX": Compare(X, ReadOperand(op)); break;
            case "CPY": Compare(Y, ReadOperand(op)); break;

            // Increments, decrements and shifts (read-modify-write)
            case "INC": case "DEC": case "ASL": case "LSR": case "ROL": case "ROR":
                ReadModifyWrite(op);
                break;
            case "INX": X = NZ((byte)(X + 1)); break;
            case "INY": Y = NZ((byte)(Y + 1)); break;
            case "DEX": X = NZ((byte)(X - 1)); break;
            case "DEY": Y = NZ((byte)(Y - 1)); break;

            // Jumps and calls
            case "JMP": PC = OperandAddress(op); break;
            case "JSR":
            {
                ushort target = OperandAddress(op);
                PushWord((ushort)(PC - 1)); // address of the JSR's last byte
                PC = target;
                break;
            }
            case "RTS": PC = (ushort)(PullWord() + 1); break;
            case "RTI":
                P = Pull();
                PC = PullWord();
                break;
            case "BRK":
                PC++; // BRK skips a padding byte
                PushWord(PC);
                Push((byte)(P | 0x30));
                I = true;
                PC = ReadWord(IrqVector);
                break;

            // Branches
            case "BCC": Branch(op, !C); break;
            case "BCS": Branch(op, C); break;
            case "BEQ": Branch(op, Z); break;
            case "BNE": Branch(op, !Z); break;
            case "BMI": Branch(op, N); break;
            case "BPL": Branch(op, !N); break;
            case "BVS": Branch(op, V); break;
            case "BVC": Branch(op, !V); break;

            // Flags
            case "CLC": C = false; break;
            case "SEC": C = true; break;
            case "CLI": I = false; break;
            case "SEI": I = true; break;
            case "CLD": D = false; break;
            case "SED": D = true; break;
            case "CLV": V = false; break;

            case "NOP": break;

            default: throw new InvalidOperationException($"Opcode {op.Mnemonic} is not implemented.");
        }
    }

    // ---- Addressing ----

    /// <summary>Consumes the operand bytes and returns the effective address.</summary>
    private ushort OperandAddress(OpcodeInfo op)
    {
        switch (op.Mode)
        {
            case AddressingMode.Immediate:
                return PC++;
            case AddressingMode.ZeroPage:
                return Read(PC++);
            case AddressingMode.ZeroPageX:
                return (byte)(Read(PC++) + X);
            case AddressingMode.ZeroPageY:
                return (byte)(Read(PC++) + Y);
            case AddressingMode.Absolute:
                return FetchWord();
            case AddressingMode.AbsoluteX:
                return Indexed(FetchWord(), X, op.PageCrossPenalty);
            case AddressingMode.AbsoluteY:
                return Indexed(FetchWord(), Y, op.PageCrossPenalty);
            case AddressingMode.Indirect:
            {
                // NMOS bug: the high byte is read from the same page, so JMP ($10FF) reads $10FF and $1000.
                ushort ptr = FetchWord();
                ushort hiAddr = (ushort)((ptr & 0xFF00) | ((ptr + 1) & 0x00FF));
                return (ushort)(Read(ptr) | (Read(hiAddr) << 8));
            }
            case AddressingMode.IndexedIndirect:
            {
                byte zp = (byte)(Read(PC++) + X);
                return (ushort)(Read(zp) | (Read((byte)(zp + 1)) << 8));
            }
            case AddressingMode.IndirectIndexed:
            {
                byte zp = Read(PC++);
                ushort baseAddr = (ushort)(Read(zp) | (Read((byte)(zp + 1)) << 8));
                return Indexed(baseAddr, Y, op.PageCrossPenalty);
            }
            default:
                throw new InvalidOperationException($"{op.Mnemonic} {op.Mode} has no operand address.");
        }
    }

    private ushort Indexed(ushort baseAddr, byte index, bool penalty)
    {
        ushort addr = (ushort)(baseAddr + index);
        if (penalty && (addr & 0xFF00) != (baseAddr & 0xFF00))
            _extraCycles++;
        return addr;
    }

    private byte ReadOperand(OpcodeInfo op) =>
        op.Mode == AddressingMode.Accumulator ? A : Read(OperandAddress(op));

    private ushort FetchWord()
    {
        ushort value = ReadWord(PC);
        PC += 2;
        return value;
    }

    // ---- Operations ----

    private byte NZ(byte value)
    {
        Z = value == 0;
        N = (value & 0x80) != 0;
        return value;
    }

    private void Compare(byte register, byte value)
    {
        C = register >= value;
        NZ((byte)(register - value));
    }

    private void Branch(OpcodeInfo op, bool condition)
    {
        sbyte offset = (sbyte)Read(PC++);
        if (!condition) return;

        ushort target = (ushort)(PC + offset);
        _extraCycles += (target & 0xFF00) != (PC & 0xFF00) ? 2 : 1;
        PC = target;
    }

    private void ReadModifyWrite(OpcodeInfo op)
    {
        bool accumulator = op.Mode == AddressingMode.Accumulator;
        ushort addr = accumulator ? (ushort)0 : OperandAddress(op);
        byte value = accumulator ? A : Read(addr);

        byte result;
        switch (op.Mnemonic)
        {
            case "INC": result = (byte)(value + 1); break;
            case "DEC": result = (byte)(value - 1); break;
            case "ASL":
                C = (value & 0x80) != 0;
                result = (byte)(value << 1);
                break;
            case "LSR":
                C = (value & 0x01) != 0;
                result = (byte)(value >> 1);
                break;
            case "ROL":
            {
                bool carryIn = C;
                C = (value & 0x80) != 0;
                result = (byte)((value << 1) | (carryIn ? 1 : 0));
                break;
            }
            case "ROR":
            {
                bool carryIn = C;
                C = (value & 0x01) != 0;
                result = (byte)((value >> 1) | (carryIn ? 0x80 : 0));
                break;
            }
            default: throw new InvalidOperationException(op.Mnemonic);
        }

        NZ(result);
        if (accumulator) A = result;
        else Write(addr, result);
    }

    private void Adc(byte value)
    {
        int carry = C ? 1 : 0;
        if (!D)
        {
            int sum = A + value + carry;
            V = (~(A ^ value) & (A ^ sum) & 0x80) != 0;
            C = sum > 0xFF;
            A = NZ((byte)sum);
            return;
        }

        // NMOS decimal mode: Z comes from the binary sum, N and V from the intermediate result.
        int lo = (A & 0x0F) + (value & 0x0F) + carry;
        if (lo >= 0x0A) lo = ((lo + 0x06) & 0x0F) + 0x10;
        int result = (A & 0xF0) + (value & 0xF0) + lo;
        Z = ((A + value + carry) & 0xFF) == 0;
        N = (result & 0x80) != 0;
        V = (~(A ^ value) & (A ^ result) & 0x80) != 0;
        if (result >= 0xA0) result += 0x60;
        C = result >= 0x100;
        A = (byte)result;
    }

    private void Sbc(byte value)
    {
        int borrow = C ? 0 : 1;
        int diff = A - value - borrow;

        // Flags always come from the binary subtraction on the NMOS 6502.
        V = ((A ^ value) & (A ^ diff) & 0x80) != 0;
        C = diff >= 0;
        NZ((byte)diff);

        if (!D)
        {
            A = (byte)diff;
            return;
        }

        int lo = (A & 0x0F) - (value & 0x0F) - borrow;
        if (lo < 0) lo = ((lo - 0x06) & 0x0F) - 0x10;
        int result = (A & 0xF0) - (value & 0xF0) + lo;
        if (result < 0) result -= 0x60;
        A = (byte)result;
    }

    // ---- Bus and stack helpers ----

    private byte Read(ushort address) => _bus.Read(address);
    private void Write(ushort address, byte value) => _bus.Write(address, value);
    private ushort ReadWord(ushort address) => (ushort)(Read(address) | (Read((ushort)(address + 1)) << 8));

    private void Push(byte value)
    {
        Write((ushort)(0x0100 | SP), value);
        SP--;
    }

    private byte Pull()
    {
        SP++;
        return Read((ushort)(0x0100 | SP));
    }

    private void PushWord(ushort value)
    {
        Push((byte)(value >> 8));
        Push((byte)value);
    }

    private ushort PullWord()
    {
        byte lo = Pull();
        byte hi = Pull();
        return (ushort)(lo | (hi << 8));
    }
}
