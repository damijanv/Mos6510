using Mos6510.Core;

namespace Mos6510.Tests;

/// <summary>
/// Runs Klaus Dormann's 6502 functional test (https://github.com/Klaus2m5/6502_65C02_functional_tests)
/// when the binary is available. Set the environment variable KLAUS_6502_TEST to the path of
/// bin_files/6502_functional_test.bin; otherwise the test does nothing.
/// The binary loads at $0000, starts at $0400 and traps in an endless loop at $3469 on success.
/// </summary>
public class FunctionalTest
{
    [Fact]
    public void KlausDormannFunctionalTest()
    {
        string? path = Environment.GetEnvironmentVariable("KLAUS_6502_TEST");
        if (string.IsNullOrEmpty(path) || !File.Exists(path)) return;

        // The 6510 I/O port at $00/$01 would interfere with the test's use of those bytes, so use plain RAM.
        var cpu = new Cpu6510(new FlatRam(File.ReadAllBytes(path))) { PC = 0x0400 };

        ushort previous = 0;
        for (long i = 0; i < 100_000_000; i++)
        {
            cpu.Step();
            Assert.False(cpu.Jammed, $"Jammed at ${cpu.PC:X4}");
            if (cpu.PC == previous) break; // trap: an instruction jumping to itself
            previous = cpu.PC;
        }
        Assert.Equal(0x3469, cpu.PC);
    }

    private sealed class FlatRam(byte[] image) : IBus
    {
        private readonly byte[] _ram = image.Length == 0x10000 ? image : [.. image, .. new byte[0x10000 - image.Length]];
        public byte Read(ushort address) => _ram[address];
        public void Write(ushort address, byte value) => _ram[address] = value;
    }
}
