using System.Buffers;
using System.Buffers.Binary;
using System.IO;
using System.Text;
using GD.SaveEditor.Services.GameData.Archives;

namespace GD.SaveEditor.Services.GameData.Waypoints;

/// <summary>A rift gate of the world map: its id (as the save file stores it) and the record of the gate.</summary>
/// <param name="Uid">The 16 bytes of the id as lowercase hex, in file order (see <see cref="GameWaypoint.Uid"/>).</param>
public sealed record WorldRiftGate(string Uid, string RecordPath);

/// <summary>
/// Reads the rift gates (waypoints) of the game world from <c>world001.map</c> in a <c>Levels.arc</c>.
/// <para>
/// The map's instance section holds named tables of entity ids; the rift gates are the one named
/// <c>"- World Riftgates"</c>:
/// <code>
/// int32 0, int32 3, string name ("- World Riftgates"), string name2,
/// int32 count, count x (16-byte uid, string record, 28 bytes)
/// </code>
/// (strings are <c>int32 length, ASCII</c>). The layout of the rest of the map is not needed: the table is found by
/// its header, the same way the gd-edit save editor does it.
/// </para>
/// </summary>
public static class WorldRiftGateReader
{
    private const string MapFileName = "world001.map";
    private const string TableName = "- World Riftgates";
    private const int EntryTailSize = 28;
    private const int MaxGates = 10_000;
    private const int MaxStringLength = 1024;

    /// <summary>Most bytes a table can take, from its header to its last entry.</summary>
    private const int MaxTableSize = 64 + MaxStringLength + MaxGates * (16 + 4 + MaxStringLength + EntryTailSize);

    /// <summary>Bytes of the map held in memory at a time; more than <see cref="MaxTableSize"/>.</summary>
    internal const int WindowSize = 16 * 1024 * 1024;

    /// <summary>The rift gates of <c>world001.map</c> in <paramref name="levelsArchivePath"/>, in the map's order.</summary>
    /// <param name="progress">Part of the map searched so far (0..1).</param>
    /// <exception cref="InvalidDataException">The archive has no world map, or its rift gate table cannot be read.</exception>
    public static IReadOnlyList<WorldRiftGate> Read(
        string levelsArchivePath, IProgress<double>? progress = null, CancellationToken cancellationToken = default)
    {
        using var archive = ArcReader.Open(levelsArchivePath);
        var entry = archive.Entries.FirstOrDefault(e => string.Equals(e.Name, MapFileName, StringComparison.OrdinalIgnoreCase))
                    ?? archive.Entries.FirstOrDefault(e => e.Name.EndsWith("/" + MapFileName, StringComparison.OrdinalIgnoreCase))
                    ?? throw new InvalidDataException($"{Path.GetFileName(levelsArchivePath)} has no {MapFileName}.");

        using var map = archive.OpenRead(entry);
        return ReadMap(map, progress, cancellationToken);
    }

    /// <summary>The rift gates of the contents of a <c>world001.map</c>.</summary>
    /// <remarks>
    /// The map can be larger than 2 GB, so it goes through one pooled window of <see cref="WindowSize"/> bytes, and the
    /// rest of it is not read once the table is found.
    /// </remarks>
    /// <exception cref="InvalidDataException">The rift gate table cannot be found or read.</exception>
    public static IReadOnlyList<WorldRiftGate> ReadMap(
        Stream map, IProgress<double>? progress = null, CancellationToken cancellationToken = default)
    {
        var header = BuildHeader();
        string? lastError = null;
        var window = ArrayPool<byte>.Shared.Rent(WindowSize);
        try
        {
            var length = map.Length;
            long read = 0;
            var filled = 0;
            var position = 0;
            var isEnd = false;
            Refill();

            while (true)
            {
                var found = window.AsSpan(position, filled - position).IndexOf(header);
                if (found < 0)
                {
                    if (isEnd)
                        break;

                    // The header may be split between this window and the next.
                    position = Math.Max(position, filled - (header.Length - 1));
                    Refill();
                    continue;
                }

                position += found;
                if (!isEnd && filled - position < MaxTableSize)
                    Refill(); // the table must be in the window as a whole

                try
                {
                    return ReadTable(window.AsSpan(position, filled - position), header.Length);
                }
                catch (InvalidDataException ex)
                {
                    // The name can also appear elsewhere: try the next one.
                    lastError = ex.Message;
                    position++;
                }
            }

            // Moves the bytes from position on to the start of the window and fills the rest of it.
            void Refill()
            {
                window.AsSpan(position, filled - position).CopyTo(window);
                filled -= position;
                position = 0;
                while (filled < WindowSize)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var count = map.Read(window.AsSpan(filled, WindowSize - filled));
                    if (count == 0)
                    {
                        isEnd = true;
                        break;
                    }

                    filled += count;
                    read += count;
                }

                progress?.Report(length > 0 ? (double)read / length : 1);
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(window);
        }

        throw new InvalidDataException(lastError is null
            ? $"The world map has no \"{TableName}\" table."
            : $"The \"{TableName}\" table of the world map could not be read: {lastError}");
    }

    /// <summary><c>int32 0, int32 3, int32 length, "- World Riftgates"</c>.</summary>
    private static byte[] BuildHeader()
    {
        var name = Encoding.ASCII.GetBytes(TableName);
        var header = new byte[12 + name.Length];
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(0), 0);
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(4), 3);
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(8), name.Length);
        name.CopyTo(header, 12);
        return header;
    }

    /// <summary>Reads from the second name of the table header to its last entry.</summary>
    private static List<WorldRiftGate> ReadTable(ReadOnlySpan<byte> map, int position)
    {
        ReadString(map, ref position); // second name of the table

        var count = ReadInt32(map, ref position);
        if (count is <= 0 or > MaxGates)
            throw new InvalidDataException($"invalid number of rift gates ({count})");

        var gates = new List<WorldRiftGate>(count);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < count; i++)
        {
            var uid = Convert.ToHexStringLower(Take(map, ref position, 16));
            var record = ReadString(map, ref position);
            Take(map, ref position, EntryTailSize);

            if (!record.StartsWith("records/", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"rift gate {i + 1} has no record (\"{record}\")");
            if (seen.Add(uid))
                gates.Add(new WorldRiftGate(uid, record.Replace('\\', '/')));
        }

        return gates;
    }

    private static string ReadString(ReadOnlySpan<byte> map, ref int position)
    {
        var length = ReadInt32(map, ref position);
        if (length is < 0 or > MaxStringLength)
            throw new InvalidDataException($"invalid string length {length} at offset {position - 4}");

        var bytes = Take(map, ref position, length);
        foreach (var b in bytes)
        {
            if (b is < 0x20 or > 0x7E)
                throw new InvalidDataException($"unexpected text at offset {position - length}");
        }

        return Encoding.ASCII.GetString(bytes);
    }

    private static int ReadInt32(ReadOnlySpan<byte> map, ref int position) =>
        BinaryPrimitives.ReadInt32LittleEndian(Take(map, ref position, 4));

    private static ReadOnlySpan<byte> Take(ReadOnlySpan<byte> map, ref int position, int count)
    {
        if (count < 0 || position > map.Length - count)
            throw new InvalidDataException("the table runs past the end of the map");

        var span = map.Slice(position, count);
        position += count;
        return span;
    }
}
