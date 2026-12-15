using System.Buffers;
using System.Buffers.Binary;
using System.IO;
using System.Text;
using K4os.Compression.LZ4;
using Microsoft.Win32.SafeHandles;

namespace GD.SaveEditor.Services.GameData.Archives;

/// <summary>One file stored in an .arc archive (e.g. <c>tags_items.txt</c> in <c>Text_EN.arc</c>).</summary>
public sealed record ArcEntry(
    string Name,
    int StorageType,
    long Offset,
    long CompressedSize,
    long DecompressedSize,
    uint Hash,
    long FileTime,
    int PartCount,
    int FirstPartIndex);

/// <summary>
/// Reads Grim Dawn resource archives (<c>Text_EN.arc</c>, <c>Items.arc</c>, ...), format version 3:
/// <code>
/// header (28 bytes): int32 magic ("ARC\0"), int32 version (3), int32 fileCount, int32 partCount,
///                    int32 partTableSize, int32 nameTableSize, int32 partTableOffset
/// part table:        partCount x (int32 offset, int32 compressedSize, int32 decompressedSize), LZ4 blocks
/// name table:        right after the part table, ASCII names
/// file table:        right after the name table, fileCount x 44 bytes (see <see cref="ArcEntry"/>)
/// </code>
/// Sizes and offsets are unsigned: the world map of an expansion unpacks to more than 2 GB.
/// </summary>
public sealed class ArcReader : IDisposable
{
    public const int Magic = 0x435241; // "ARC\0"
    public const int SupportedVersion = 3;

    private const int HeaderSize = 28;
    private const int PartSize = 12;
    private const int EntrySize = 44;

    private readonly SafeFileHandle _handle;
    private readonly long _length;
    private readonly long _partTableOffset;

    private ArcReader(SafeFileHandle handle, long length, long partTableOffset, IReadOnlyList<ArcEntry> entries)
    {
        _handle = handle;
        _length = length;
        _partTableOffset = partTableOffset;
        Entries = entries;
    }

    /// <summary>Files of the archive, in the archive's order (entries without a name are left out).</summary>
    public IReadOnlyList<ArcEntry> Entries { get; }

    /// <summary>Whether <paramref name="path"/> starts with a version 3 .arc header.</summary>
    public static bool LooksValid(string path)
    {
        try
        {
            using var handle = File.OpenHandle(path);
            Span<byte> header = stackalloc byte[8];
            return RandomAccess.Read(handle, header, 0) == 8
                   && BinaryPrimitives.ReadInt32LittleEndian(header) == Magic
                   && BinaryPrimitives.ReadInt32LittleEndian(header[4..]) == SupportedVersion;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <exception cref="InvalidDataException">The file is not a version 3 .arc archive or is damaged.</exception>
    public static ArcReader Open(string path)
    {
        var handle = File.OpenHandle(path);
        try
        {
            var length = RandomAccess.GetLength(handle);
            var header = ReadExactly(handle, length, 0, HeaderSize);

            if (BinaryPrimitives.ReadInt32LittleEndian(header) != Magic)
                throw new InvalidDataException($"{Path.GetFileName(path)} is not a game archive.");
            var version = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(4));
            if (version != SupportedVersion)
                throw new InvalidDataException($"{Path.GetFileName(path)} has archive version {version}; only version {SupportedVersion} is supported.");

            var fileCount = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(8));
            var partTableSize = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(16));
            var nameTableSize = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(20));
            var partTableOffset = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(24));

            var nameTableOffset = (long)partTableOffset + partTableSize;
            var names = ReadExactly(handle, length, nameTableOffset, nameTableSize);
            var table = ReadExactly(handle, length, nameTableOffset + nameTableSize, checked(fileCount * EntrySize));

            var entries = new List<ArcEntry>(fileCount);
            for (var i = 0; i < fileCount; i++)
            {
                var e = table.AsSpan(i * EntrySize, EntrySize);
                var nameLength = BinaryPrimitives.ReadInt32LittleEndian(e[36..]);
                var nameOffset = BinaryPrimitives.ReadInt32LittleEndian(e[40..]);
                if (nameLength <= 0 || nameOffset < 0 || nameOffset + nameLength > names.Length)
                    continue;

                entries.Add(new ArcEntry(
                    Name: Encoding.ASCII.GetString(names, nameOffset, nameLength).TrimEnd('\0'),
                    StorageType: BinaryPrimitives.ReadInt32LittleEndian(e),
                    Offset: BinaryPrimitives.ReadUInt32LittleEndian(e[4..]),
                    CompressedSize: BinaryPrimitives.ReadUInt32LittleEndian(e[8..]),
                    DecompressedSize: BinaryPrimitives.ReadUInt32LittleEndian(e[12..]),
                    Hash: BinaryPrimitives.ReadUInt32LittleEndian(e[16..]),
                    FileTime: BinaryPrimitives.ReadInt64LittleEndian(e[20..]),
                    PartCount: BinaryPrimitives.ReadInt32LittleEndian(e[28..]),
                    FirstPartIndex: BinaryPrimitives.ReadInt32LittleEndian(e[32..])));
            }

            return new ArcReader(handle, length, partTableOffset, entries);
        }
        catch
        {
            handle.Dispose();
            throw;
        }
    }

    /// <summary>Contents of <paramref name="entry"/>, decompressed.</summary>
    /// <remarks>
    /// The parts are read (and decompressed) straight into the returned array; the part table and the compressed bytes
    /// go through pooled buffers, so reading an icon allocates nothing but its contents.
    /// </remarks>
    /// <exception cref="InvalidDataException">
    /// The entry is damaged, or larger than one array can hold (see <see cref="OpenRead"/>).
    /// </exception>
    public byte[] ReadFile(ArcEntry entry)
    {
        // Stored as is in one piece.
        if (IsStoredWhole(entry))
            return ReadExactly(_handle, _length, entry.Offset, ToArrayLength(entry, entry.CompressedSize));

        var tableSize = PartTableSize(entry);
        var table = ArrayPool<byte>.Shared.Rent(tableSize);
        byte[]? compressed = null;
        try
        {
            ReadPartTable(entry, table.AsSpan(0, tableSize));

            // The parts decide the size: the array is allocated once, whatever the file table says.
            long size = 0;
            for (var i = 0; i < entry.PartCount; i++)
                size += ParsePart(table, i).DecompressedSize;

            var output = new byte[ToArrayLength(entry, size)];
            var written = 0;
            for (var i = 0; i < entry.PartCount; i++)
            {
                var part = ParsePart(table, i);
                var target = output.AsSpan(written, (int)part.DecompressedSize);
                if (part.IsStored)
                    ReadExactly(_handle, _length, part.Offset, target);
                else
                    Decompress(entry, part, target, ref compressed);
                written += target.Length;
            }

            return output;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(table);
            if (compressed is not null)
                ArrayPool<byte>.Shared.Return(compressed);
        }
    }

    /// <summary>
    /// Contents of <paramref name="entry"/> as a forward-only stream that decompresses one part at a time: for files
    /// too large for memory (the world map of an expansion unpacks to more than 2 GB). Dispose it before the archive.
    /// </summary>
    /// <exception cref="InvalidDataException">The entry is damaged (also thrown while reading).</exception>
    public Stream OpenRead(ArcEntry entry)
    {
        if (IsStoredWhole(entry))
            return new EntryStream(this, entry, [new Part(entry.Offset, entry.CompressedSize, entry.DecompressedSize)]);

        var table = new byte[PartTableSize(entry)];
        ReadPartTable(entry, table);
        var parts = new Part[entry.PartCount];
        for (var i = 0; i < parts.Length; i++)
            parts[i] = ParsePart(table, i);
        return new EntryStream(this, entry, parts);
    }

    private static bool IsStoredWhole(ArcEntry entry) =>
        entry.StorageType == 1 && entry.CompressedSize == entry.DecompressedSize;

    private static int ToArrayLength(ArcEntry entry, long size) =>
        size <= Array.MaxLength
            ? (int)size
            : throw new InvalidDataException($"{entry.Name} is too large to be read at once ({size:N0} bytes).");

    private static int PartTableSize(ArcEntry entry)
    {
        if (entry.PartCount < 0 || entry.FirstPartIndex < 0 || entry.PartCount > Array.MaxLength / PartSize)
            throw new InvalidDataException($"{entry.Name} has an invalid part table.");
        return entry.PartCount * PartSize;
    }

    private void ReadPartTable(ArcEntry entry, Span<byte> table) =>
        ReadExactly(_handle, _length, _partTableOffset + (long)entry.FirstPartIndex * PartSize, table);

    private static Part ParsePart(ReadOnlySpan<byte> table, int index)
    {
        var part = table.Slice(index * PartSize, PartSize);
        return new Part(
            BinaryPrimitives.ReadUInt32LittleEndian(part),
            BinaryPrimitives.ReadUInt32LittleEndian(part[4..]),
            BinaryPrimitives.ReadUInt32LittleEndian(part[8..]));
    }

    /// <summary>Decompresses <paramref name="part"/> into <paramref name="target"/> (of exactly its size).</summary>
    /// <param name="buffer">Pooled buffer for the compressed bytes, grown when needed; the caller returns it.</param>
    private void Decompress(ArcEntry entry, in Part part, Span<byte> target, ref byte[]? buffer)
    {
        // Checked before the buffer is rented: a damaged size must not allocate gigabytes.
        if (part.Offset + part.CompressedSize > _length || part.CompressedSize > Array.MaxLength)
            throw new InvalidDataException("The archive points outside the file.");

        var size = (int)part.CompressedSize;
        if (buffer is null || buffer.Length < size)
        {
            if (buffer is not null)
            {
                ArrayPool<byte>.Shared.Return(buffer);
                buffer = null;
            }

            buffer = ArrayPool<byte>.Shared.Rent(size);
        }

        var source = buffer.AsSpan(0, size);
        ReadExactly(_handle, _length, part.Offset, source);
        if (LZ4Codec.Decode(source, target) != target.Length)
            throw new InvalidDataException($"{entry.Name} could not be decompressed.");
    }

    /// <summary>A row of the part table.</summary>
    private readonly record struct Part(long Offset, long CompressedSize, long DecompressedSize)
    {
        public bool IsStored => CompressedSize == DecompressedSize;
    }

    /// <summary>The parts of one entry, one after another (see <see cref="OpenRead"/>).</summary>
    private sealed class EntryStream : Stream
    {
        private readonly ArcReader _archive;
        private readonly ArcEntry _entry;
        private readonly Part[] _parts;
        private int _partIndex;
        private long _partPosition;
        private long _position;
        private byte[]? _compressed;

        // The current part, when it was decompressed here because the caller's buffer was smaller.
        private byte[]? _part;
        private bool _isPartLoaded;

        public EntryStream(ArcReader archive, ArcEntry entry, Part[] parts)
        {
            _archive = archive;
            _entry = entry;
            _parts = parts;
            Length = parts.Sum(p => p.DecompressedSize);
        }

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length { get; }

        public override long Position
        {
            get => _position;
            set => throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

        public override int Read(Span<byte> buffer)
        {
            if (buffer.IsEmpty)
                return 0;

            while (_partIndex < _parts.Length && _partPosition == _parts[_partIndex].DecompressedSize)
            {
                _partIndex++;
                _partPosition = 0;
                _isPartLoaded = false;
            }

            if (_partIndex == _parts.Length)
                return 0;

            var part = _parts[_partIndex];
            var count = (int)Math.Min(buffer.Length, part.DecompressedSize - _partPosition);
            var target = buffer[..count];
            if (part.IsStored)
            {
                ArcReader.ReadExactly(_archive._handle, _archive._length, part.Offset + _partPosition, target);
            }
            else if (!_isPartLoaded && count == part.DecompressedSize)
            {
                // The whole part fits: no copy.
                _archive.Decompress(_entry, part, target, ref _compressed);
            }
            else
            {
                if (!_isPartLoaded)
                    LoadPart(part);
                _part.AsSpan((int)_partPosition, count).CopyTo(target);
            }

            _partPosition += count;
            _position += count;
            return count;
        }

        private void LoadPart(in Part part)
        {
            var size = ToArrayLength(_entry, part.DecompressedSize);
            if (_part is null || _part.Length < size)
            {
                if (_part is not null)
                {
                    ArrayPool<byte>.Shared.Return(_part);
                    _part = null;
                }

                _part = ArrayPool<byte>.Shared.Rent(size);
            }

            _archive.Decompress(_entry, part, _part.AsSpan(0, size), ref _compressed);
            _isPartLoaded = true;
        }

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (_compressed is not null)
                ArrayPool<byte>.Shared.Return(_compressed);
            if (_part is not null)
                ArrayPool<byte>.Shared.Return(_part);
            _compressed = null;
            _part = null;
            _partIndex = _parts.Length;
            base.Dispose(disposing);
        }
    }

    public void Dispose() => _handle.Dispose();

    private static byte[] ReadExactly(SafeFileHandle handle, long fileLength, long offset, int count)
    {
        // Checked before the array is allocated: a damaged size must not allocate gigabytes.
        if (count < 0 || offset < 0 || offset + count > fileLength)
            throw new InvalidDataException("The archive points outside the file.");

        var buffer = new byte[count];
        ReadExactly(handle, fileLength, offset, buffer);
        return buffer;
    }

    private static void ReadExactly(SafeFileHandle handle, long fileLength, long offset, Span<byte> buffer)
    {
        if (offset < 0 || offset + buffer.Length > fileLength)
            throw new InvalidDataException("The archive points outside the file.");

        var read = 0;
        while (read < buffer.Length)
        {
            var n = RandomAccess.Read(handle, buffer[read..], offset + read);
            if (n == 0)
                throw new InvalidDataException("Unexpected end of the archive.");
            read += n;
        }
    }
}
