using Mos6510.Core;

namespace Mos6510.Tests;

public class SampleProgramTests
{
    [Fact]
    public void SampleProgram_AssemblesAndRuns()
    {
        var result = new Assembler().Assemble(Mos6510.App.SampleProgram.Source);
        Assert.True(result.Success, string.Join("\n", result.Errors));

        var memory = new Memory();
        result.LoadInto(memory);
        memory.Load(Cpu6510.ResetVector, [(byte)result.StartAddress, (byte)(result.StartAddress >> 8)]);
        var cpu = new Cpu6510(memory);
        cpu.Reset();
        Assert.Equal(0xC000, cpu.PC);

        for (int i = 0; i < 10_000 && memory.Read(cpu.PC) != 0x00; i++) cpu.Step();

        Assert.Equal(0x00, memory.Read(cpu.PC)); // stopped at BRK
        Assert.Equal(0x17, memory.Read((ushort)result.Symbols["result"]));
        for (int i = 0; i < 8; i++) Assert.Equal(i, memory.Read((ushort)(0x0200 + i)));
        Assert.Equal("HELLO 6510!".Select(c => CharacterRom.ToScreenCode(c)), Enumerable.Range(0, 11).Select(i => memory.Read((ushort)(0x0400 + i))));
        Assert.Equal(1, memory.Read(0xD020));
        Assert.Equal(0xFF, cpu.SP);
        Assert.Equal(0x00, cpu.A); // zero terminator of the message
        Assert.Equal(11, cpu.X);   // message length
        Assert.Equal(0x22, cpu.Y);
    }
}
