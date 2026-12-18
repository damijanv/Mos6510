using Mos6510.Core;

namespace Mos6510.Tests;

/// <summary>Assembles a snippet at $1000, runs it until BRK, and exposes the CPU and memory.</summary>
internal sealed class TestMachine
{
    public Memory Memory { get; } = new();
    public Cpu6510 Cpu { get; }

    public TestMachine() => Cpu = new Cpu6510(Memory);

    public static TestMachine Run(string source, int maxInstructions = 10_000)
    {
        var m = new TestMachine();
        m.Load(source);
        m.RunUntilBrk(maxInstructions);
        return m;
    }

    public void Load(string source)
    {
        var result = new Assembler().Assemble("*= $1000\n" + source);
        Assert.True(result.Success, string.Join("\n", result.Errors));
        result.LoadInto(Memory);
        Memory.Load(Cpu6510.ResetVector, [0x00, 0x10]);
        Cpu.Reset();
    }

    public void RunUntilBrk(int maxInstructions = 10_000)
    {
        for (int i = 0; i < maxInstructions; i++)
        {
            if (Memory.Read(Cpu.PC) == 0x00) return;
            Cpu.Step();
            Assert.False(Cpu.Jammed, $"CPU jammed at ${Cpu.PC:X4}");
        }
        Assert.Fail("Program did not reach BRK.");
    }

    /// <summary>Cycles used by the first instruction of the program.</summary>
    public static int CyclesOf(string source, Action<TestMachine>? setup = null)
    {
        var m = new TestMachine();
        m.Load(source);
        setup?.Invoke(m);
        return m.Cpu.Step();
    }
}
