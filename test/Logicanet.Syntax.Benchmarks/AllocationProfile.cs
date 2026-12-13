using System.Diagnostics.Tracing;

namespace Logicanet.Syntax.Benchmarks;

/// <summary>
/// Which types the parser allocates, by bytes: <c>dotnet Logicanet.Syntax.Benchmarks.dll allocations [rounds]</c>.
/// </summary>
/// <remarks>
/// The runtime raises an allocation event about every 100 KB allocated, naming the type of the object that crossed
/// the threshold, so the counts are a sample proportional to bytes. Unlike EventPipe CPU sampling, which can only
/// stop a thread at a GC safe point, this is not biased towards particular code. No stacks: the type is the clue.
/// </remarks>
internal sealed class AllocationProfile : EventListener
{
    private readonly Dictionary<string, (long Bytes, int Events)> byType = new Dictionary<string, (long, int)>(StringComparer.Ordinal);
    private bool listening;

    public static void Run(int rounds)
    {
        string[] sources = Corpus.Sources();
        Corpus.ParseAll(sources);

        using var profile = new AllocationProfile();
        long before = GC.GetAllocatedBytesForCurrentThread();
        profile.listening = true;
        for (int r = 0; r < rounds; r++)
        {
            Corpus.ParseAll(sources);
        }

        profile.listening = false;
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        long sampled = 0;
        lock (profile.byType)
        {
            foreach ((long bytes, _) in profile.byType.Values)
            {
                sampled += bytes;
            }

            Console.WriteLine($"{allocated / rounds / 1e6:F1} MB allocated per corpus parse ({rounds} rounds, {sampled / 1e6:F0} MB sampled)");
            foreach (var (type, (bytes, events)) in profile.byType.OrderByDescending(static e => e.Value.Bytes).Take(30))
            {
                Console.WriteLine($"{100.0 * bytes / sampled,6:F1} %  {allocated / rounds * bytes / sampled / 1e6,6:F2} MB  {events,6}  {type}");
            }
        }
    }

    protected override void OnEventSourceCreated(EventSource eventSource)
    {
        if (eventSource.Name == "Microsoft-Windows-DotNETRuntime")
        {
            // GC keyword, verbose: GCAllocationTick.
            EnableEvents(eventSource, EventLevel.Verbose, (EventKeywords)0x1);
        }
    }

    protected override void OnEventWritten(EventWrittenEventArgs eventData)
    {
        if (!listening || eventData.EventName is null || !eventData.EventName.StartsWith("GCAllocationTick", StringComparison.Ordinal)
            || eventData.PayloadNames is null || eventData.Payload is null)
        {
            return;
        }

        string type = "?";
        long amount = 0;
        for (int i = 0; i < eventData.PayloadNames.Count; i++)
        {
            switch (eventData.PayloadNames[i])
            {
                case "TypeName":
                    type = eventData.Payload[i] as string ?? "?";
                    break;
                case "AllocationAmount64":
                    amount = Convert.ToInt64(eventData.Payload[i], System.Globalization.CultureInfo.InvariantCulture);
                    break;
            }
        }

        lock (byType)
        {
            byType[type] = byType.TryGetValue(type, out var entry) ? (entry.Bytes + amount, entry.Events + 1) : (amount, 1);
        }
    }
}
