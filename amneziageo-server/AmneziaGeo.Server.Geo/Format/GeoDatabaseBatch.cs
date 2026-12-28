namespace AmneziaGeo.Server.Geo.Format;

internal static class GeoDatabaseBatch
{
    internal delegate IReadOnlyList<T> Entry<T>(ReadOnlySpan<byte> bytes);

    internal static IReadOnlyDictionary<string, IReadOnlyList<T>> Read<T>(
        Stream stream,
        IReadOnlyList<string> codes,
        Func<ProtoStream, int, string> codeOf,
        Entry<T> read)
    {
        var pending = new HashSet<string>(codes, StringComparer.Ordinal);
        var found = new Dictionary<string, IReadOnlyList<T>>(StringComparer.Ordinal);
        var reader = new ProtoStream(stream);
        try
        {
            while (pending.Count > 0 && reader.TryReadTag(out var field, out var wire))
            {
                if (field != 1 || wire != 2)
                {
                    reader.Skip(wire);
                    continue;
                }

                var length = reader.ReadLength();
                var start = reader.Position;
                var code = codeOf(reader, length);
                var end = start + length;
                if (!pending.Remove(code))
                {
                    reader.Seek(end);
                    continue;
                }

                reader.Seek(start);
                var buffer = reader.Rent(length);
                try
                {
                    var bytes = buffer.AsSpan(0, length);
                    found[code] = read(bytes);
                }
                catch (Exception ex) when (Unreadable(ex))
                {
                }
                finally
                {
                    ProtoStream.Return(buffer);
                }
            }
        }
        catch (Exception ex) when (Unreadable(ex))
        {
        }

        return found;
    }

    internal static bool Unreadable(Exception ex) =>
        ex is InvalidDataException or ArgumentException or FormatException or EndOfStreamException or NotSupportedException or IOException;
}
