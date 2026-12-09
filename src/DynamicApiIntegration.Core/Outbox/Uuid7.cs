using System.Buffers.Binary;
using System.Security.Cryptography;

namespace DynamicApiIntegration.Core.Outbox;

/// <summary>Creates RFC 9562 version 7 UUIDs: a millisecond timestamp followed by random bits, so ids sort by creation time.</summary>
internal static class Uuid7
{
    public static Guid Create(DateTimeOffset timestamp)
    {
        Span<byte> bytes = stackalloc byte[16];
        RandomNumberGenerator.Fill(bytes);
        Span<byte> millis = stackalloc byte[8];
        BinaryPrimitives.WriteInt64BigEndian(millis, timestamp.ToUnixTimeMilliseconds());
        millis[2..].CopyTo(bytes);
        bytes[6] = (byte)(0x70 | (bytes[6] & 0x0F));
        bytes[8] = (byte)(0x80 | (bytes[8] & 0x3F));
        return new Guid(bytes, bigEndian: true);
    }
}
