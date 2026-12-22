using System;
using System.Runtime.InteropServices;
using Fixture.Generated;

internal static unsafe class Program
{
    private static nuint observed;
    private static int calls;

    [UnmanagedCallersOnly]
    private static void Observe(nuint token)
    {
        observed = token;
        calls++;
    }

    private static void Check(bool ok, string name)
    {
        if (!ok)
            throw new InvalidOperationException(name);
    }

    private static void Main()
    {
        Check((nuint)sizeof(Bindings.Update) == Bindings.update_size(), "struct size");
        Check(
            (nuint)Marshal.OffsetOf<Bindings.Update>("payload") == Bindings.payload_offset(),
            "alignment"
        );
        Check(
            (nuint)Marshal.OffsetOf<Bindings.Update>("delta") == Bindings.delta_offset(),
            "nested layout"
        );

        nint handle = Bindings.counter_open();
        Check(handle != 0, "opaque pointer");
        ReadOnlySpan<byte> data = "Ćao\0🦀"u8;
        fixed (byte* bytes = data)
        {
            var value = new Bindings.Update
            {
                tag = 255,
                payload = new Bindings.Payload { bytes = bytes, length = (nuint)data.Length },
                delta = -7,
            };
            nuint token = nuint.MaxValue - 31;
            Check(Bindings.counter_apply(handle, value, &Observe, token) == -7, "by-value call");
            Check(observed == token && calls == 1, "callback");
            Bindings.Update* result = Bindings.counter_latest(handle);
            Check(result != null && result->tag == 255 && result->delta == -7, "pointer return");
            var payload = result->payload;
            Check(payload.bytes == bytes && payload.length == (nuint)data.Length, "borrowed span");
            Check(
                data.SequenceEqual(
                    new ReadOnlySpan<byte>(payload.bytes, checked((int)payload.length))
                ),
                "UTF-8"
            );
        }
        Console.WriteLine("PASS NativeAOT ABI layout, sync calls, nested spans and callback");
    }
}
