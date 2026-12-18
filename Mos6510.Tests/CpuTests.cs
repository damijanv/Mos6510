using Mos6510.Core;

namespace Mos6510.Tests;

public class CpuTests
{
    [Fact]
    public void OpcodeTable_HasAll151DocumentedOpcodes()
    {
        Assert.Equal(151, OpcodeTable.All.Count());
        Assert.Equal(56, OpcodeTable.Mnemonics.Count());
    }

    [Fact]
    public void Reset_LoadsVectorAndInitialState()
    {
        var m = new TestMachine();
        m.Memory.Load(0xFFFC, [0x34, 0x12]);
        m.Cpu.Reset();
        Assert.Equal(0x1234, m.Cpu.PC);
        Assert.Equal(0xFD, m.Cpu.SP);
        Assert.True(m.Cpu.I);
    }

    // ---- Loads, stores, transfers ----

    [Theory]
    [InlineData("LDA #$00", 0x00, true, false)]
    [InlineData("LDA #$80", 0x80, false, true)]
    [InlineData("LDA #$42", 0x42, false, false)]
    public void Lda_SetsZeroAndNegative(string code, int a, bool z, bool n)
    {
        var m = TestMachine.Run(code);
        Assert.Equal(a, m.Cpu.A);
        Assert.Equal(z, m.Cpu.Z);
        Assert.Equal(n, m.Cpu.N);
    }

    [Fact]
    public void LoadAndStore_AllAddressingModes()
    {
        var m = TestMachine.Run("""
                ldx #$02
                ldy #$03
                lda #$11
                sta $10         ; zp
                sta $10,x       ; zp,x  -> $12
                sta $2000       ; abs
                sta $2000,x     ; abs,x -> $2002
                sta $2000,y     ; abs,y -> $2003
                lda #$00
                sta $20
                lda #$30
                sta $21         ; pointer $20 -> $3000
                lda #$22
                sta ($1E,x)     ; ($1E+2)=$20 -> $3000
                sta ($20),y     ; $3000+3 = $3003
                stx $40
                stx $40,y       ; $43
                stx $2100
                sty $50
                sty $50,x       ; $52
                sty $2101
                lda $10
                ldx $2002
                ldy $2003
                brk
                """);
        var mem = m.Memory;
        Assert.Equal(0x11, mem.Read(0x10));
        Assert.Equal(0x11, mem.Read(0x12));
        Assert.Equal(0x11, mem.Read(0x2000));
        Assert.Equal(0x11, mem.Read(0x2002));
        Assert.Equal(0x11, mem.Read(0x2003));
        Assert.Equal(0x22, mem.Read(0x3000));
        Assert.Equal(0x22, mem.Read(0x3003));
        Assert.Equal(0x02, mem.Read(0x40));
        Assert.Equal(0x02, mem.Read(0x43));
        Assert.Equal(0x02, mem.Read(0x2100));
        Assert.Equal(0x03, mem.Read(0x50));
        Assert.Equal(0x03, mem.Read(0x52));
        Assert.Equal(0x03, mem.Read(0x2101));
        Assert.Equal(0x11, m.Cpu.A);
        Assert.Equal(0x11, m.Cpu.X);
        Assert.Equal(0x11, m.Cpu.Y);
    }

    [Fact]
    public void ZeroPageIndexed_WrapsWithinZeroPage()
    {
        var m = TestMachine.Run("ldx #$10\nlda #$77\nsta $F8,x\nbrk");
        Assert.Equal(0x77, m.Memory.Read(0x0008));
        Assert.Equal(0x00, m.Memory.Read(0x0108));
    }

    [Fact]
    public void Transfers()
    {
        var m = TestMachine.Run("lda #$80\ntax\ntay\nldx #$00\ntxs\ntsx\nbrk");
        Assert.Equal(0x80, m.Cpu.Y);
        Assert.Equal(0x00, m.Cpu.SP);
        Assert.Equal(0x00, m.Cpu.X);
        Assert.True(m.Cpu.Z);

        m = TestMachine.Run("ldx #$05\ntxa\nldy #$FF\ntya\nbrk");
        Assert.Equal(0xFF, m.Cpu.A);
        Assert.True(m.Cpu.N);
    }

    [Fact]
    public void Txs_DoesNotChangeFlags()
    {
        var m = TestMachine.Run("ldx #$00\nlda #$01\ntxs\nbrk");
        Assert.False(m.Cpu.Z); // flags from LDA #$01, not from TXS
    }

    // ---- Arithmetic ----

    [Theory]
    [InlineData(0x01, 0x01, false, 0x02, false, false, false, false)]
    [InlineData(0xFF, 0x01, false, 0x00, true, true, false, false)]
    [InlineData(0x7F, 0x01, false, 0x80, false, false, true, true)]
    [InlineData(0x80, 0x80, false, 0x00, true, true, true, false)]
    [InlineData(0x01, 0x01, true, 0x03, false, false, false, false)]
    public void Adc_Binary(int a, int value, bool carryIn, int result, bool c, bool z, bool v, bool n)
    {
        var m = TestMachine.Run($"{(carryIn ? "sec" : "clc")}\nlda #{a}\nadc #{value}\nbrk");
        Assert.Equal(result, m.Cpu.A);
        Assert.Equal(c, m.Cpu.C);
        Assert.Equal(z, m.Cpu.Z);
        Assert.Equal(v, m.Cpu.V);
        Assert.Equal(n, m.Cpu.N);
    }

    [Theory]
    [InlineData(0x05, 0x03, true, 0x02, true, false)]
    [InlineData(0x03, 0x05, true, 0xFE, false, false)]
    [InlineData(0x80, 0x01, true, 0x7F, true, true)]
    [InlineData(0x05, 0x03, false, 0x01, true, false)]
    public void Sbc_Binary(int a, int value, bool carryIn, int result, bool c, bool v)
    {
        var m = TestMachine.Run($"{(carryIn ? "sec" : "clc")}\nlda #{a}\nsbc #{value}\nbrk");
        Assert.Equal(result, m.Cpu.A);
        Assert.Equal(c, m.Cpu.C);
        Assert.Equal(v, m.Cpu.V);
    }

    [Theory]
    [InlineData(0x09, 0x01, false, 0x10, false)]
    [InlineData(0x58, 0x46, true, 0x05, true)]
    [InlineData(0x99, 0x01, false, 0x00, true)]
    [InlineData(0x12, 0x34, false, 0x46, false)]
    public void Adc_Decimal(int a, int value, bool carryIn, int result, bool c)
    {
        var m = TestMachine.Run($"sed\n{(carryIn ? "sec" : "clc")}\nlda #{a}\nadc #{value}\nbrk");
        Assert.Equal(result, m.Cpu.A);
        Assert.Equal(c, m.Cpu.C);
    }

    [Theory]
    [InlineData(0x10, 0x01, 0x09, true)]
    [InlineData(0x46, 0x12, 0x34, true)]
    [InlineData(0x00, 0x01, 0x99, false)]
    public void Sbc_Decimal(int a, int value, int result, bool c)
    {
        var m = TestMachine.Run($"sed\nsec\nlda #{a}\nsbc #{value}\nbrk");
        Assert.Equal(result, m.Cpu.A);
        Assert.Equal(c, m.Cpu.C);
    }

    [Theory]
    [InlineData("cmp", 0x10, 0x10, true, true, false)]
    [InlineData("cmp", 0x10, 0x20, false, false, true)]
    [InlineData("cmp", 0x20, 0x10, true, false, false)]
    [InlineData("cpx", 0x10, 0x10, true, true, false)]
    [InlineData("cpy", 0x05, 0x06, false, false, true)]
    public void Compare(string op, int reg, int value, bool c, bool z, bool n)
    {
        string load = op switch { "cmp" => "lda", "cpx" => "ldx", _ => "ldy" };
        var m = TestMachine.Run($"{load} #{reg}\n{op} #{value}\nbrk");
        Assert.Equal(c, m.Cpu.C);
        Assert.Equal(z, m.Cpu.Z);
        Assert.Equal(n, m.Cpu.N);
    }

    [Fact]
    public void IncrementsAndDecrements()
    {
        var m = TestMachine.Run("""
                lda #$FF
                sta $10
                inc $10         ; -> 0, Z
                ldx #$00
                dex             ; -> FF
                ldy #$7F
                iny             ; -> 80
                lda #$01
                sta $2000
                dec $2000       ; -> 0
                inx             ; -> 0
                dey             ; -> 7F
                brk
                """);
        Assert.Equal(0x00, m.Memory.Read(0x10));
        Assert.Equal(0x00, m.Memory.Read(0x2000));
        Assert.Equal(0x00, m.Cpu.X);
        Assert.Equal(0x7F, m.Cpu.Y);
        Assert.False(m.Cpu.N);
    }

    // ---- Logic and shifts ----

    [Fact]
    public void LogicOperations()
    {
        Assert.Equal(0x0F, TestMachine.Run("lda #$FF\nand #$0F\nbrk").Cpu.A);
        Assert.Equal(0xFF, TestMachine.Run("lda #$F0\nora #$0F\nbrk").Cpu.A);
        Assert.Equal(0xF0, TestMachine.Run("lda #$FF\neor #$0F\nbrk").Cpu.A);
    }

    [Fact]
    public void Bit_CopiesBits7And6()
    {
        var m = TestMachine.Run("lda #$C0\nsta $10\nlda #$01\nbit $10\nbrk");
        Assert.True(m.Cpu.Z);
        Assert.True(m.Cpu.N);
        Assert.True(m.Cpu.V);
        Assert.Equal(0x01, m.Cpu.A);
    }

    [Fact]
    public void Shifts()
    {
        var m = TestMachine.Run("lda #$81\nasl a\nbrk");
        Assert.Equal(0x02, m.Cpu.A);
        Assert.True(m.Cpu.C);

        m = TestMachine.Run("lda #$81\nlsr\nbrk");
        Assert.Equal(0x40, m.Cpu.A);
        Assert.True(m.Cpu.C);

        m = TestMachine.Run("sec\nlda #$80\nrol a\nbrk");
        Assert.Equal(0x01, m.Cpu.A);
        Assert.True(m.Cpu.C);

        m = TestMachine.Run("sec\nlda #$01\nror a\nbrk");
        Assert.Equal(0x80, m.Cpu.A);
        Assert.True(m.Cpu.C);
        Assert.True(m.Cpu.N);

        m = TestMachine.Run("lda #$40\nsta $2000\nasl $2000\nclc\nror $2000\nlsr $2000\nsec\nrol $2000\nbrk");
        Assert.Equal(0x41, m.Memory.Read(0x2000));
    }

    // ---- Branches, jumps, stack ----

    [Fact]
    public void Branches_LoopCounts()
    {
        var m = TestMachine.Run("ldx #$00\nldy #$0A\nloop: inx\ndey\nbne loop\nbrk");
        Assert.Equal(0x0A, m.Cpu.X);
    }

    [Theory]
    [InlineData("clc", "bcc", true)]
    [InlineData("sec", "bcs", true)]
    [InlineData("lda #0", "beq", true)]
    [InlineData("lda #1", "bne", true)]
    [InlineData("lda #$80", "bmi", true)]
    [InlineData("lda #$01", "bpl", true)]
    [InlineData("clv", "bvc", true)]
    [InlineData("clv", "bvs", false)]
    [InlineData("sec", "bcc", false)]
    public void Branch_Conditions(string setup, string branch, bool taken)
    {
        var m = TestMachine.Run($"ldx #0\n{setup}\n{branch} skip\nldx #1\nskip: brk");
        Assert.Equal(taken ? 0 : 1, m.Cpu.X);
    }

    [Fact]
    public void JsrRts_UseTheStack()
    {
        var m = TestMachine.Run("ldx #$FF\ntxs\njsr sub\nldy #$01\nbrk\nsub: lda #$42\nrts");
        Assert.Equal(0x42, m.Cpu.A);
        Assert.Equal(0x01, m.Cpu.Y);
        Assert.Equal(0xFF, m.Cpu.SP);
        // JSR at $1003 pushes $1005 (its last byte)
        Assert.Equal(0x10, m.Memory.Read(0x01FF));
        Assert.Equal(0x05, m.Memory.Read(0x01FE));
    }

    [Fact]
    public void PushAndPull()
    {
        var m = TestMachine.Run("lda #$12\npha\nlda #$34\npha\npla\ntax\npla\nbrk");
        Assert.Equal(0x34, m.Cpu.X);
        Assert.Equal(0x12, m.Cpu.A);
        Assert.Equal(0xFD, m.Cpu.SP);
    }

    [Fact]
    public void PhpPlp_PushesBreakAndUnusedBits()
    {
        var m = TestMachine.Run("sec\nsed\nphp\nclc\ncld\nplp\nbrk");
        Assert.True(m.Cpu.C);
        Assert.True(m.Cpu.D);
        Assert.Equal(0x3D, m.Memory.Read(0x01FD)); // 0011 1101 = B, unused, D, I, C
    }

    [Fact]
    public void Jmp_Indirect_HasPageWrapBug()
    {
        var m = TestMachine.Run("""
                lda #$00
                sta $20FF
                lda #$30
                sta $2000       ; buggy high byte comes from $2000
                lda #$40
                sta $2100       ; correct high byte would be $2100
                jmp ($20FF)
                """, maxInstructions: 20);
        Assert.Equal(0x3000, m.Cpu.PC);
    }

    [Fact]
    public void Brk_And_Rti()
    {
        var m = new TestMachine();
        m.Load("""
                cli
                brk
                .byte $FF       ; padding byte skipped by BRK
                ldx #$01
                .byte $02       ; undocumented opcode: halts here
                handler:
                lda #$99
                rti
                """);
        m.Memory.Load(Cpu6510.IrqVector, [0x06, 0x10]);
        for (int i = 0; i < 10 && !m.Cpu.Jammed; i++) m.Cpu.Step();

        Assert.True(m.Cpu.Jammed);
        Assert.Equal(0x99, m.Cpu.A);
        Assert.Equal(0x01, m.Cpu.X);
        Assert.False(m.Cpu.I); // restored by RTI
        Assert.Equal(0x30, m.Memory.Read(0x01FB) & 0x30); // BRK pushes P with B and bit 5 set
    }

    [Fact]
    public void Irq_IsMaskedByI_Nmi_IsNot()
    {
        var m = new TestMachine();
        m.Load("sei\nnop\nnop\ncli\nnop\nbrk");
        m.Memory.Load(Cpu6510.IrqVector, [0x00, 0x20]);
        m.Memory.Load(Cpu6510.NmiVector, [0x00, 0x30]);

        m.Cpu.Step(); // SEI
        m.Cpu.IrqLine = true;
        m.Cpu.Step(); // NOP (IRQ masked)
        Assert.Equal(0x1002, m.Cpu.PC);

        m.Cpu.TriggerNmi();
        Assert.Equal(7, m.Cpu.Step());
        Assert.Equal(0x3000, m.Cpu.PC);
        Assert.Equal(0x00, m.Memory.Read(0x01FB) & 0x10); // B clear in hardware interrupt

        m.Cpu.PC = 0x1003;
        m.Cpu.Step(); // CLI
        m.Cpu.Step(); // IRQ taken
        Assert.Equal(0x2000, m.Cpu.PC);
    }

    [Fact]
    public void UndocumentedOpcode_JamsCpu()
    {
        var m = new TestMachine();
        m.Load(".byte $02");
        Assert.Equal(0, m.Cpu.Step());
        Assert.True(m.Cpu.Jammed);
        Assert.Equal(0x1000, m.Cpu.PC);
    }

    // ---- Cycles ----

    [Theory]
    [InlineData("lda #1", 2)]
    [InlineData("lda $10", 3)]
    [InlineData("lda $2000", 4)]
    [InlineData("sta $2000,x", 5)]
    [InlineData("inc $2000,x", 7)]
    [InlineData("jsr $2000", 6)]
    [InlineData("jmp ($2000)", 5)]
    [InlineData("pha", 3)]
    [InlineData("brk", 7)]
    public void Cycles_Base(string code, int cycles) => Assert.Equal(cycles, TestMachine.CyclesOf(code));

    [Fact]
    public void Cycles_PageCrossingAddsOne()
    {
        Assert.Equal(4, TestMachine.CyclesOf("lda $20F0,x", m => m.Cpu.X = 0x0F));
        Assert.Equal(5, TestMachine.CyclesOf("lda $20F0,x", m => m.Cpu.X = 0x10));
        Assert.Equal(5, TestMachine.CyclesOf("lda $20F0,y", m => m.Cpu.Y = 0x10));
        Assert.Equal(5, TestMachine.CyclesOf("sta $20F0,x", m => m.Cpu.X = 0x10)); // stores never add
        Assert.Equal(6, TestMachine.CyclesOf("lda ($20),y", m =>
        {
            m.Memory.Write(0x20, 0xFF);
            m.Memory.Write(0x21, 0x20);
            m.Cpu.Y = 1;
        }));
    }

    [Fact]
    public void Cycles_Branches()
    {
        Assert.Equal(2, TestMachine.CyclesOf("bcs *+4", m => m.Cpu.C = false)); // not taken
        Assert.Equal(3, TestMachine.CyclesOf("bcc *+4", m => m.Cpu.C = false)); // taken, same page

        var m = new TestMachine();
        m.Load("brk");
        m.Memory.Load(0x10F0, [0x90, 0x20]); // BCC +$20 crosses into $11xx
        m.Cpu.PC = 0x10F0;
        m.Cpu.C = false;
        Assert.Equal(4, m.Cpu.Step());
        Assert.Equal(0x1112, m.Cpu.PC);
    }

    // ---- 6510 I/O port ----

    [Fact]
    public void IoPort_OutputsReadBackInputsReadPins()
    {
        var mem = new Memory();
        Assert.Equal(0x2F, mem.Read(0x0000));
        Assert.Equal(0x37, mem.Read(0x0001));

        mem.Write(0x0000, 0x00); // all inputs
        Assert.Equal(0x17, mem.Read(0x0001));

        mem.Write(0x0000, 0x3F); // all outputs
        mem.Write(0x0001, 0x05);
        Assert.Equal(0x05, mem.Read(0x0001));
    }
}
