using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Linq;

namespace Tns.Tools.Terrain;

/// <summary>
/// Time spent in named parts of a bake, added up over all threads, for finding what to speed up.
/// Printed only when TNS_PROFILE=1. Times are thread time, so with 14 threads they add up to about
/// 14 times the wall clock.
/// </summary>
public static class Profile
{
    public static readonly bool On = Environment.GetEnvironmentVariable("TNS_PROFILE") == "1";
    private static readonly ConcurrentDictionary<string, long[]> Totals = new();

    public readonly struct Timer : IDisposable
    {
        private readonly string _name;
        private readonly long _start;

        public Timer(string name)
        {
            _name = name;
            _start = On ? Stopwatch.GetTimestamp() : 0;
        }

        public void Dispose()
        {
            if (!On) return;
            long[] slot = Totals.GetOrAdd(_name, _ => new long[2]);
            System.Threading.Interlocked.Add(ref slot[0], Stopwatch.GetTimestamp() - _start);
            System.Threading.Interlocked.Increment(ref slot[1]);
        }
    }

    public static Timer Time(string name) => new(name);

    public static void Print()
    {
        if (!On || Totals.IsEmpty) return;
        Console.WriteLine("  profile (thread seconds, calls):");
        foreach (var (name, slot) in Totals.OrderByDescending(p => p.Value[0]))
        {
            Console.WriteLine($"    {name,-28} {slot[0] / (double)Stopwatch.Frequency,9:0.0} s {slot[1],10:#,0}");
        }

        Totals.Clear();
    }
}
