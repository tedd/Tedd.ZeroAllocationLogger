# Tedd.ZeroAllocationLogger

High-throughput, allocation-free-in-steady-state logging to memory-mapped files. Supports UTF-8 text, atomic multi-field writes, and compact schema-based binary events.

[![NuGet](https://img.shields.io/nuget/v/Tedd.ZeroAllocationLogger.svg)](https://www.nuget.org/packages/Tedd.ZeroAllocationLogger)

## Install

```shell
dotnet add package Tedd.ZeroAllocationLogger
```

Targets .NET 9 and .NET 10. Binary serialization uses [Tedd.SpanUtils](https://github.com/tedd/Tedd.SpanUtils) 2.0.0.

## UTF-8 logging

```csharp
using Tedd.ZeroAllocationLogger;

using var logger = new Logger();
logger.Open("application.log");

// UTF-8 literals skip UTF-16 transcoding.
logger.WriteLine("Application started"u8);

// Existing strings and character spans encode directly into the file.
logger.WriteLine("Unicode: 日本語 😀");

// No boxing or intermediate strings. One scope keeps the entire entry together.
using (logger.AcquireScopedLock())
{
    logger.WriteDateTimeStamp(DateTime.UtcNow);
    logger.Write("Client "u8);
    logger.Write(12345);
    logger.WriteSpace();
    logger.WriteLine("connected"u8);
}

logger.Flush();
```

Use the static `Log` facade for one process-wide destination or instantiate independent `Logger` objects for different files. Always close or dispose them. Opening an existing file appends; reopening a logger closes its previous file first.

Supported text overloads include byte spans, char spans, strings, signed and unsigned integers, floating-point numbers, decimal, Boolean, char, IPv4/IPv6/DNS endpoints and date/time formats. A single write or line is mutually exclusive with other writers; a scoped lock groups multiple calls into one indivisible sequence with respect to other writers. A lock scope is synchronous, thread-affine and must not be copied or held across an await.

## Compact structured binary logging

Use a stable event ID to identify an application-defined field schema. No per-event field names, strings for numeric values, reflection, or boxing.

```csharp
using Tedd.ZeroAllocationLogger;

using var logger = new Logger();
logger.Open("events.bin");

// Allocate once per producer, outside the hot loop.
Span<byte> buffer = stackalloc byte[256];
var entry = new BinaryLogRecord(buffer, eventId: 42, utcTicks: DateTime.UtcNow.Ticks);
entry.Write(12345);               // Int32, little endian
entry.Write(12.75);               // Double, little endian
entry.Write("connected");         // Length-prefixed UTF-8
entry.WriteVInt(300);              // Compact unsigned EBML data integer
entry.Write("payload"u8);         // Length-prefixed bytes
logger.WriteRecord(in entry);      // One atomic framed write
```

A binary record is a stack-only builder backed by your supplied buffer. A too-small buffer throws; discard the partial record rather than logging it. Build a new record for each event (reusing the buffer is safe after WriteRecord returns). Keep binary and text logs in separate files.

### Decode

```csharp
using Tedd;
using Tedd.ZeroAllocationLogger;

ReadOnlySpan<byte> remaining = File.ReadAllBytes("events.bin");
while (BinaryLogReader.TryRead(ref remaining, out uint id, out long ticks, out var fields))
{
    if (id != 42) continue; // Can skip unknown schemas.
    var reader = new ReadOnlySpanStream(fields);
    int client = reader.ReadInt32LE();
    double duration = reader.ReadDoubleLE();
    string state = reader.ReadSizedString(); // Allocates the decoded string.
    ulong count = reader.ReadVInt().Value;
    ReadOnlySpan<byte> payload = reader.ReadSizedReadOnlySpan();
}
```

The framing reader itself does not allocate. For large files, use an externally managed memory-mapped span or read frames in chunks instead of loading the entire file. TryRead returns false without advancing for incomplete or invalid-length framing; it does not validate event-specific fields.

### Binary wire format (version 1)

| Field | Encoding |
|---|---|
| Payload length | 4-byte little-endian signed Int32, excluding the length itself |
| Event ID | 4-byte little-endian UInt32 |
| UTC ticks | 8-byte little-endian Int64, .NET DateTime ticks |
| Fields | Application schema, in write order |

All numeric fields use fixed-width little-endian SpanUtils encoding, apart from explicitly chosen VInt values (1–8 bytes). Strings and byte spans use SpanUtils WriteSized: a compact byte-count prefix followed by the bytes. Boolean, char, Guid, and decimal follow the corresponding SpanUtils encodings. There is no global file header or schema registry; version and evolve event IDs in your application. The minimum frame is 16 bytes.

## Performance and durability contract

- Logging writes directly to mapped memory. UTF-16 strings are transcoded directly into the destination without renting or allocating a temporary buffer.
- File ownership and position are synchronized with a dedicated lock, including growth, flush and close. No asynchronous queue is needed.
- Constructor parameters control minimum map growth (default 64 MiB) and the automatic flush interval in bytes (default 6,553,600; zero disables automatic flush). Larger growth reduces remaps at the cost of more reserved file space.
- Zero managed allocation refers to successful, warmed-up writes within an existing mapping, including record creation in caller-owned buffers. Opening, mapping growth, disposal, exceptions, contention-related runtime initialization, reading content, and caller-created strings are **not** part of that guarantee.
- Mapped writes are buffered and are not a per-event durable disk commit. Flush requests writeback. Closing truncates unused mapping space. A crash can leave trailing reserved space or an incomplete record; text logs are not compatible with ordinary tail tools while open. Use the logical Length while the logger is open.
- Writes after close throw InvalidOperationException; closing an already closed logger is safe. EndPoint formatting supports DNS and IP endpoints; logger endpoint text uses a bounded 1024-byte temporary stack buffer.
- This is a synchronous local-file logger, not a distributed logging framework. Use external file rotation and retention policies appropriate to your application.

## Validation and benchmark

Run the test suite with coverage:

```shell
dotnet test src/Tedd.ZeroAllocationLogger.Tests -c Release --collect "XPlat Code Coverage"
```

The release suite exercises text and binary encoding, all public overloads, parallel writes, growth, append/reopen, invalid records, exception cleanup, and steady-state managed allocations. Local .NET 10.0.15 release run: 38 passed; 330/330 instrumented lines and 70/70 branches covered.

An independent DotNetLab 1.1.0 live benchmark harness is provided in `benchmarks/DotNetLab`. Build it with the installed DotNetLab binaries (override DotNetLabBin for another installation). With no arguments it executes a warmed-up million-event timing and allocation smoke test:

```shell
dotnet run --project benchmarks/DotNetLab -c Release
```

To expose its registered logger scenario to DotNetLab, pass a workspace directory as the sole argument. Use live_benchmark with variants text and binary; each batch creates a new mapped file outside the timed window and validates its final logical length.

Exploratory DotNetLab 1.1.0 measurements on Windows x64 / .NET 10.0.15, 15 samples per variant, flush disabled, within an existing 128 MiB mapping:

| Path | Mean ns/event | Approx. events/s | Managed thread B/event |
|---|---:|---:|---:|
| UTF-8 text (12 bytes plus newline) | 46.92 | 21.3 million | 0 |
| Binary (event ID, ticks, Int32, UTF-8 field) | 113.51 | 8.8 million | 0 |

These are different workloads, not a speedup comparison. DotNetLab flagged timing variability/drift; the results are descriptive, not stable performance guarantees. Neither includes setup, remapping, periodic flush or final durable I/O.

## License

[Apache License, Version 2.0](LICENSE). Earlier versions retain their original licenses.
