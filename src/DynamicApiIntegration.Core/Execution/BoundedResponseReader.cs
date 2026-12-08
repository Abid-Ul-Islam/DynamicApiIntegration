using System.Text;

namespace DynamicApiIntegration.Core.Execution;

/// <summary>A response body read up to a limit.</summary>
/// <param name="Text">The decoded text.</param>
/// <param name="IsTruncated">Whether the body was longer than the limit.</param>
public sealed record BoundedBody(string Text, bool IsTruncated);

/// <summary>Reads a response body as a stream, stopping at a byte limit, so a huge response never fills memory.</summary>
public static class BoundedResponseReader
{
    private const int ChunkSize = 16 * 1024;

    /// <summary>Reads the body.</summary>
    /// <param name="content">The response content.</param>
    /// <param name="maxBytes">The maximum number of bytes kept.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    public static async Task<BoundedBody> ReadAsync(HttpContent? content, int maxBytes, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(maxBytes);
        if (content is null)
        {
            return new BoundedBody(string.Empty, false);
        }

        var stream = await content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        await using (stream.ConfigureAwait(false))
        {
            var buffer = new byte[Math.Min(maxBytes, ChunkSize) + 1];
            var length = 0;
            var truncated = false;
            while (true)
            {
                if (length == buffer.Length)
                {
                    if (length > maxBytes)
                    {
                        truncated = true;
                        break;
                    }

                    Array.Resize(ref buffer, Math.Min(buffer.Length * 2, maxBytes + 1));
                }

                var read = await stream.ReadAsync(buffer.AsMemory(length), cancellationToken).ConfigureAwait(false);
                if (read == 0)
                {
                    break;
                }

                length += read;
            }

            if (length > maxBytes)
            {
                truncated = true;
                length = maxBytes;
            }

            return new BoundedBody(Decode(buffer.AsSpan(0, length), GetEncoding(content), truncated), truncated);
        }
    }

    private static Encoding GetEncoding(HttpContent content)
    {
        var charset = content.Headers.ContentType?.CharSet?.Trim('"');
        if (!string.IsNullOrEmpty(charset))
        {
            try
            {
                return Encoding.GetEncoding(charset);
            }
            catch (ArgumentException)
            {
            }
        }

        return Encoding.UTF8;
    }

    private static string Decode(ReadOnlySpan<byte> bytes, Encoding encoding, bool truncated)
    {
        var preamble = encoding.Preamble;
        if (preamble.Length > 0 && bytes.StartsWith(preamble))
        {
            bytes = bytes[preamble.Length..];
        }

        // When truncated, a multi-byte character may be cut in half; flush: false drops the incomplete tail.
        var decoder = encoding.GetDecoder();
        var chars = new char[encoding.GetMaxCharCount(bytes.Length)];
        var count = decoder.GetChars(bytes, chars, flush: !truncated);
        return new string(chars, 0, count);
    }
}
