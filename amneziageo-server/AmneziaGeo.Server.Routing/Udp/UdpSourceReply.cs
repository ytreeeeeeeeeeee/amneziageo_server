using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace AmneziaGeo.Server.Routing.Udp;

/// <summary>
/// Sends a shared UDP reply from the address the client reached.
/// </summary>
[SupportedOSPlatform("linux")]
internal static partial class UdpSourceReply
{
    private const int NoWait = 0x40;
    private const int Interrupted = 4;
    private const int Unavailable = 11;
    private const int IPv4Level = 0;
    private const int IPv4PacketInfo = 8;
    private const int IPv6Level = 41;
    private const int IPv6PacketInfo = 50;

    public static async ValueTask SendAsync(Socket socket, ReadOnlyMemory<byte> packet, SocketAddress destination, IPAddress source,
        int interfaceIndex, CancellationToken ct)
    {
        for (var attempt = 0; attempt < 4; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            var error = Transmit(socket, packet.Span, destination, source, interfaceIndex);
            if (error == 0)
            {
                return;
            }

            if (error == Interrupted)
            {
                continue;
            }

            if (error != Unavailable)
            {
                throw new SocketException(error);
            }

            await Task.Delay(TimeSpan.FromMilliseconds(2), ct).ConfigureAwait(false);
        }
    }

    private static unsafe int Transmit(Socket socket, ReadOnlySpan<byte> packet, SocketAddress destination, IPAddress source, int interfaceIndex)
    {
        var ipv4 = source.AddressFamily == AddressFamily.InterNetwork;
        var length = sizeof(Ancillary) + (ipv4 ? 12 : 20);
        var aligned = (length + IntPtr.Size - 1) & ~(IntPtr.Size - 1);
        Span<byte> control = stackalloc byte[aligned];
        control.Clear();
        var header = new Ancillary
        {
            Length = (nuint)length,
            Level = ipv4 ? IPv4Level : IPv6Level,
            Type = ipv4 ? IPv4PacketInfo : IPv6PacketInfo,
        };
        MemoryMarshal.Write(control, in header);
        var info = control[sizeof(Ancillary)..];
        if (ipv4)
        {
            _ = source.TryWriteBytes(info[4..8], out _);
        }
        else
        {
            _ = source.TryWriteBytes(info[..16], out _);
            if (source.IsIPv6LinkLocal && interfaceIndex > 0)
            {
                BinaryPrimitives.WriteInt32LittleEndian(info[16..], interfaceIndex);
            }
        }

        fixed (byte* bytes = packet, payload = control, target = destination.Buffer.Span)
        {
            var vector = new Vector { Data = bytes, Length = (nuint)packet.Length };
            var message = new Message
            {
                Name = target,
                NameLength = (uint)destination.Size,
                Vectors = &vector,
                VectorCount = 1,
                Control = payload,
                ControlLength = (nuint)control.Length,
            };
            return Send(socket.SafeHandle, &message, NoWait) >= 0 ? 0 : Marshal.GetLastPInvokeError();
        }
    }

    [LibraryImport("libc", EntryPoint = "sendmsg", SetLastError = true)]
    private static unsafe partial nint Send(SafeSocketHandle socket, Message* message, int flags);

    [StructLayout(LayoutKind.Sequential)]
    private unsafe struct Vector
    {
        public byte* Data;
        public nuint Length;
    }

    [StructLayout(LayoutKind.Sequential)]
    private unsafe struct Message
    {
        public byte* Name;
        public uint NameLength;
        public Vector* Vectors;
        public nuint VectorCount;
        public byte* Control;
        public nuint ControlLength;
        public int Flags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Ancillary
    {
        public nuint Length;
        public int Level;
        public int Type;
    }
}
