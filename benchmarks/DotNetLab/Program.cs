using System.Diagnostics;
using Tedd.ZeroAllocationLogger;
using Tedd.DotNetLab.Harness;
using Tedd.DotNetLab.Contracts;

if (args.Length == 1)
{
    var registry = new ScenarioRegistry();
    registry.Register(new LoggingScenario());
    using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(5));
    var host = new HarnessHost(registry, args[0]);
    Console.WriteLine($"PID: {Environment.ProcessId}");
    await host.ListenAsync(cts.Token);
}
else
{
    foreach (string mode in new[] { "text", "binary" })
    {
        using var logger = new Logger(128*1024*1024, 0);
        string path = Path.Combine(Path.GetTempPath(), Guid.NewGuid()+".log");
        logger.Open(path);
        Run(logger, 20000, mode);
        long alloc = GC.GetAllocatedBytesForCurrentThread();
        long start = Stopwatch.GetTimestamp();
        Run(logger, 1000000, mode);
        double elapsed = Stopwatch.GetElapsedTime(start).TotalSeconds;
        long delta = GC.GetAllocatedBytesForCurrentThread()-alloc;
        Console.WriteLine($"{mode}: {elapsed*1000:F2} ms, {1000000/elapsed:N0} events/s, {delta} B");
        logger.Close();
        File.Delete(path);
    }
}
static void Run(Logger logger, int n, string mode)
{
    Span<byte> buf = stackalloc byte[256];
    for (int i=0;i<n;i++)
    {
        if (mode == "binary")
        {
            var r = new BinaryLogRecord(buf, 42, 12345);
            r.Write(i);
            r.Write("Hello world!");
            logger.WriteRecord(in r);
        }
        else logger.WriteLine("Hello world!");
    }
}
sealed class LoggingScenario : ISynchronousScenario
{
    Logger? _logger;
    string _path = Path.Combine(Path.GetTempPath(), Guid.NewGuid()+".log");
    string _variant = "text";
    long _expected;
    public ScenarioDescriptor Describe() => new("logger", "1", Wire.Hash("logger-v1"), ResetLevel.LogicalState,
        ThreadAffinity.Any, false, "One logged event", ["text","binary"]);
    public void Prepare(ScenarioContext context) { _variant=context.Variant; _logger=new Logger(128*1024*1024,0); }
    public void Reset(ResetContext context) { _logger!.Close(); File.Delete(_path); _logger.Open(_path); _expected=0; }
    public long ExecuteBatch(int operationCount)
    {
        Span<byte> buf = stackalloc byte[256];
        for(int i=0;i<operationCount;i++)
        {
            if(_variant=="binary")
            {
                var r = new BinaryLogRecord(buf,42,12345);
                r.Write(i);
                r.Write("Hello world!");
                _logger!.WriteRecord(in r);
                _expected += r.WrittenSpan.Length+4;
            }
            else { _logger!.WriteLine("Hello world!"u8); _expected += 12+Environment.NewLine.Length; }
        }
        return operationCount;
    }
    public ValidationResult Validate() => new(_logger!.Length==_expected);
    public void Cleanup() { _logger?.Dispose(); File.Delete(_path); }
}
