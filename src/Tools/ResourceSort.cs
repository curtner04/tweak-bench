using System;
using System.Collections.Generic;
using System.Linq;

namespace TweakBench.Tools
{
    internal enum ResourceColumn { App, Processor, Graphics, Memory, VideoMemory, Network }

    /// <summary>Sort by the underlying measurements before formatting, rounding or limiting the list.</summary>
    internal sealed class ResourceSort
    {
        public ResourceColumn? Column { get; private set; }
        public bool Descending { get; private set; }

        public ResourceSort(ResourceColumn? initial = null)
        {
            if (initial.HasValue) Select(initial.Value);
        }

        public void Select(ResourceColumn column)
        {
            Descending = Column == column ? !Descending : column != ResourceColumn.App;
            Column = column;
        }

        public IEnumerable<AppUse> Sort(IEnumerable<AppUse> apps)
        {
            return Order(apps, a => a.Name, a => a.Cpu, a => a.Gpu, a => a.Memory, a => a.GpuMemory, a => a.Net)
                .ThenBy(a => a.Key, StringComparer.OrdinalIgnoreCase);
        }

        public IEnumerable<ProcUse> Sort(IEnumerable<ProcUse> processes)
        {
            return Order(processes, p => p.Image, p => p.Cpu, p => p.Gpu, p => p.Memory, p => p.GpuMemory, p => p.Net)
                .ThenBy(p => p.Pid);
        }

        public IEnumerable<AppRecord> Sort(IEnumerable<AppRecord> apps)
        {
            // Timeline starts with its original combined activity ranking.
            if (!Column.HasValue) return apps.OrderByDescending(a => Math.Max(a.Cpu * 2, Math.Max(a.Gpu, Math.Max(a.MemMb / 1024.0, Math.Min(100, a.Net / 5)))));
            return Order(apps, a => a.Name, a => a.Cpu, a => a.Gpu, a => a.MemMb, a => a.VramMb, a => a.Net)
                .ThenBy(a => a.Key, StringComparer.OrdinalIgnoreCase);
        }

        IOrderedEnumerable<T> Order<T>(IEnumerable<T> rows, Func<T, string> name, Func<T, double> cpu,
            Func<T, double> gpu, Func<T, long> memory, Func<T, long> video, Func<T, double> network)
        {
            var names = StringComparer.CurrentCultureIgnoreCase;
            IOrderedEnumerable<T> sorted;
            switch (Column)
            {
                case ResourceColumn.App:
                    return Descending ? rows.OrderByDescending(name, names) : rows.OrderBy(name, names);
                case ResourceColumn.Graphics:
                    sorted = By(rows, gpu).ThenByDescending(video).ThenByDescending(cpu);
                    break;
                case ResourceColumn.Memory:
                    sorted = By(rows, memory).ThenByDescending(cpu);
                    break;
                case ResourceColumn.VideoMemory:
                    sorted = By(rows, video).ThenByDescending(gpu);
                    break;
                case ResourceColumn.Network:
                    // Apps whose network use Windows does not tell (NaN) come last in both directions.
                    var known = rows.OrderBy(r => double.IsNaN(network(r)));
                    sorted = (Descending ? known.ThenByDescending(network) : known.ThenBy(network)).ThenByDescending(cpu);
                    break;
                default:
                    sorted = By(rows, cpu).ThenByDescending(gpu).ThenByDescending(memory);
                    break;
            }
            return sorted.ThenBy(name, names);
        }

        IOrderedEnumerable<T> By<T, TKey>(IEnumerable<T> rows, Func<T, TKey> metric)
        {
            return Descending ? rows.OrderByDescending(metric) : rows.OrderBy(metric);
        }
    }
}
