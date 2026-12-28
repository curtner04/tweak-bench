namespace TweakBench.Tools
{
    /// <summary>How long the load tests run. The page offers these; each part can still be changed on its own.</summary>
    public sealed class DiagPreset
    {
        public string Name = "", Tip = "";
        public int Cpu, Cores, MemoryMb, Memory, Gpu;

        public static readonly DiagPreset Quick = new DiagPreset { Name = "Quick (about a minute)", Tip = "A short load on the processor and part of the memory", Cpu = 30, MemoryMb = 2048 };
        public static readonly DiagPreset Thorough = new DiagPreset { Name = "Thorough (15 to 20 minutes)", Tip = "Every core together and alone, most of the free memory, and each graphics card", Cpu = 300, Cores = 160, Memory = 300, Gpu = 180 };
        public static readonly DiagPreset Long = new DiagPreset { Name = "Long (about 2 hours)", Tip = "For faults that only show once in a while. Leave the PC alone while it runs.", Cpu = 1800, Cores = 960, Memory = 2700, Gpu = 1200 };
        public static readonly DiagPreset[] All = { Quick, Thorough, Long };

        public void Fill(DiagOptions o) { o.CpuSeconds = Cpu; o.CoreSeconds = Cores; o.MemoryMb = MemoryMb; o.MemorySeconds = Memory; o.GpuSeconds = Gpu; }
    }
}
