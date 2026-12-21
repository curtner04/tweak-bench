using System.Linq;
using TweakBench.Tools;

namespace TweakBench.Tests
{
    public static class ResourceSortTests
    {
        public static void Run(T t)
        {
            var apps = new[]
            {
                new AppUse { Key = "b", Name = "alpha", Cpu = 2.03, Gpu = 10, Memory = 800L << 20, GpuMemory = 2L << 30 },
                new AppUse { Key = "a", Name = "Alpha", Cpu = 2.03, Gpu = 10, Memory = 800L << 20, GpuMemory = 2L << 30 },
                new AppUse { Key = "c", Name = "Bravo", Cpu = 2.02, Gpu = 90, Memory = 4L << 30, GpuMemory = 10L << 20 },
                new AppUse { Key = "d", Name = "Delta", Cpu = 10.2, Gpu = 10, Memory = (800L << 20) + 1 }
            };
            var sort = new ResourceSort(ResourceColumn.Processor);
            string Keys() => string.Concat(sort.Sort(apps).Select(a => a.Key));
            t.Equal("dabc", Keys(), "processor uses fractional measurements with deterministic ties");
            sort.Select(ResourceColumn.Processor);
            t.Equal("cabd", Keys(), "processor reversed");
            sort.Select(ResourceColumn.App);
            t.Equal("abcd", Keys(), "names ignore case and ties use stable app keys");
            sort.Select(ResourceColumn.App);
            t.Equal("dcab", Keys(), "reverse names");
            sort.Select(ResourceColumn.Graphics);
            t.Equal("cabd", Keys(), "graphics ties still use video memory");
            sort.Select(ResourceColumn.Memory);
            t.Equal("cdab", Keys(), "memory ordered in bytes before rounding or choosing units");
            sort.Select(ResourceColumn.VideoMemory);
            t.Equal("abcd", Keys(), "video memory largest first");
            sort.Select(ResourceColumn.VideoMemory);
            t.Equal("dcab", Keys(), "zero video memory first when ascending");
            t.Equal("dcab", string.Concat(sort.Sort(apps.Reverse()).Select(a => a.Key)), "stable across sample enumeration changes");
            t.Equal("bacd", string.Concat(apps.Select(a => a.Key)), "sorting leaves the sample untouched");
            sort.Select(ResourceColumn.Network);
            apps[0].NetDown = 5; apps[0].NetUp = 1; apps[2].NetDown = 40; apps[2].NetUp = 0; apps[3].NetDown = 0; apps[3].NetUp = 0;
            t.Equal("cbda", Keys(), "network busiest first, unknown last");
            sort.Select(ResourceColumn.Network);
            t.Equal("dbca", Keys(), "network reversed, unknown still last");
            sort.Select(ResourceColumn.VideoMemory); sort.Select(ResourceColumn.VideoMemory);
            var procs = new[] { new ProcUse { Pid = 8 }, new ProcUse { Pid = 2 }, new ProcUse { Pid = 1, GpuMemory = 9 } };
            t.Check(sort.Sort(procs).Select(p => p.Pid).SequenceEqual(new[] { 2, 8, 1 }), "details use active direction and break ties by numeric process ID");
            var moment = new ResourceSort();
            var records = new[] { new AppRecord { Name = "Alpha", Cpu = 3, VramMb = 200 }, new AppRecord { Name = "Bravo", Gpu = 9 } };
            t.Equal("Bravo", moment.Sort(records).First().Name, "timeline starts ranked by combined activity");
            moment.Select(ResourceColumn.VideoMemory);
            t.Equal("Alpha", moment.Sort(records).First().Name, "timeline uses recorded video memory");
            t.Check(!sort.Descending, "changing timeline leaves live sorting alone");
        }
    }
}
