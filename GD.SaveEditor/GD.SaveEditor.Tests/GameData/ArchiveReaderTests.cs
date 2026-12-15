using System.Buffers.Binary;
using System.Text;
using GD.SaveEditor.Services.GameData.Archives;
using GD.SaveEditor.Tests.Support;
using K4os.Compression.LZ4;

namespace GD.SaveEditor.Tests.GameData;

public sealed class ArchiveReaderTests : IDisposable
{
    private readonly TempFolder _folder = new();

    public void Dispose() => _folder.Dispose();

    #region .arc

    [Fact]
    public void Arc_ReadsAFileOfCompressedAndStoredParts()
    {
        var first = Pattern(3000, 7);
        var second = Pattern(500, 11);
        var third = Pattern(2000, 3);
        var path = WriteArc(("items/a.tex", [(first, true), (second, false), (third, true)]));

        using var archive = ArcReader.Open(path);

        var entry = Assert.Single(archive.Entries);
        Assert.Equal("items/a.tex", entry.Name);
        Assert.Equal([.. first, .. second, .. third], archive.ReadFile(entry));
    }

    [Fact]
    public void Arc_ReadsEveryFileOnItsOwn()
    {
        var a = Pattern(4096, 5);
        var b = Pattern(64, 9);
        var path = WriteArc(("a.txt", [(a, true)]), ("b.txt", [(b, true)]));

        using var archive = ArcReader.Open(path);

        // Read in reverse and twice: the pooled buffer of one read must not leak into the next.
        Assert.Equal(b, archive.ReadFile(archive.Entries[1]));
        Assert.Equal(a, archive.ReadFile(archive.Entries[0]));
        Assert.Equal(b, archive.ReadFile(archive.Entries[1]));
    }

    [Fact]
    public void Arc_ReadsAFileStoredInOnePiece()
    {
        var contents = Encoding.ASCII.GetBytes("tagHello=Hello");
        var path = WriteArc([("text.txt", [(contents, false)])], storedWhole: true);

        using var archive = ArcReader.Open(path);

        Assert.Equal(contents, archive.ReadFile(archive.Entries[0]));
    }

    [Fact]
    public void Arc_RefusesAPartOutsideTheFile()
    {
        var path = WriteArc(("a.txt", [(Pattern(100, 1), true)]));
        using (var archive = ArcReader.Open(path))
            Assert.NotEmpty(archive.ReadFile(archive.Entries[0]));

        // Point the part past the end of the file.
        var bytes = File.ReadAllBytes(path);
        var partTable = BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(24));
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(partTable), (uint)bytes.Length);
        File.WriteAllBytes(path, bytes);

        using var damaged = ArcReader.Open(path);
        Assert.Throws<InvalidDataException>(() => damaged.ReadFile(damaged.Entries[0]));
    }

    [Theory]
    [InlineData(7)]     // smaller than a part
    [InlineData(1000)]
    [InlineData(8192)]  // larger than every part
    public void Arc_StreamsTheSameContentsAsReadFile(int bufferSize)
    {
        var path = WriteArc(("a.map", [(Pattern(3000, 7), true), (Pattern(500, 11), false), ([], false), (Pattern(2000, 3), true)]));
        using var archive = ArcReader.Open(path);
        using var stream = archive.OpenRead(archive.Entries[0]);
        using var copy = new MemoryStream();

        Assert.Equal(5500, stream.Length);
        stream.CopyTo(copy, bufferSize);

        Assert.Equal(archive.ReadFile(archive.Entries[0]), copy.ToArray());
        Assert.Equal(5500, stream.Position);
    }

    [Fact]
    public void Arc_StreamsAFileStoredInOnePiece()
    {
        var contents = Pattern(3000, 7);
        var path = WriteArc([("a.map", [(contents, false)])], storedWhole: true);
        using var archive = ArcReader.Open(path);
        using var stream = archive.OpenRead(archive.Entries[0]);
        using var copy = new MemoryStream();

        stream.CopyTo(copy, 64);

        Assert.Equal(contents, copy.ToArray());
    }

    [Fact]
    public void Arc_RefusesToReadAFileLargerThanAnArrayAtOnce()
    {
        var path = WriteArc(("a.map", [(Pattern(3000, 7), true)]));
        var bytes = File.ReadAllBytes(path);
        var partTable = BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(24));
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(partTable + 8), 3_000_000_000);
        File.WriteAllBytes(path, bytes);

        using var archive = ArcReader.Open(path);

        var error = Assert.Throws<InvalidDataException>(() => archive.ReadFile(archive.Entries[0]));
        Assert.Contains("too large", error.Message);
    }

    /// <summary>Bytes in runs of <paramref name="step"/>: they compress well.</summary>
    private static byte[] Pattern(int length, int step)
    {
        var bytes = new byte[length];
        for (var i = 0; i < length; i++)
            bytes[i] = (byte)(i / step % 251);
        return bytes;
    }

    /// <summary>
    /// A version 3 .arc archive: header, part data, part table, name table, file table. Parts marked compressed are
    /// LZ4 blocks (when that makes them smaller), the others are stored as is; <c>storedWhole</c> stores each file in
    /// one piece without parts (storage type 1).
    /// </summary>
    private string WriteArc(params (string Name, (byte[] Data, bool Compress)[] Parts)[] files) => WriteArc(files, storedWhole: false);

    private string WriteArc((string Name, (byte[] Data, bool Compress)[] Parts)[] files, bool storedWhole)
    {
        using var data = new MemoryStream();
        data.Write(new byte[28]);

        var parts = new List<(uint Offset, int Compressed, int Decompressed)>();
        var entries = new List<(int StorageType, uint Offset, int Compressed, int Decompressed, int PartCount, int FirstPart)>();
        foreach (var (_, fileParts) in files)
        {
            var first = parts.Count;
            var start = (uint)data.Position;
            var total = 0;
            foreach (var (bytes, compress) in fileParts)
            {
                var stored = bytes;
                if (compress)
                {
                    var target = new byte[LZ4Codec.MaximumOutputSize(bytes.Length)];
                    var length = LZ4Codec.Encode(bytes, target);
                    if (length > 0 && length < bytes.Length)
                        stored = target[..length];
                }

                parts.Add(((uint)data.Position, stored.Length, bytes.Length));
                data.Write(stored);
                total += bytes.Length;
            }

            entries.Add(storedWhole
                ? (1, start, total, total, 0, 0)
                : (3, start, (int)(data.Position - start), total, fileParts.Length, first));
        }

        var partTableOffset = (int)data.Position;
        foreach (var (offset, compressed, decompressed) in parts)
        {
            WriteInt(data, (int)offset);
            WriteInt(data, compressed);
            WriteInt(data, decompressed);
        }

        var partTableSize = (int)data.Position - partTableOffset;
        var nameOffsets = new List<int>();
        var nameStart = (int)data.Position;
        foreach (var (name, _) in files)
        {
            nameOffsets.Add((int)data.Position - nameStart);
            data.Write(Encoding.ASCII.GetBytes(name + "\0"));
        }

        var nameTableSize = (int)data.Position - nameStart;
        for (var i = 0; i < entries.Count; i++)
        {
            var e = entries[i];
            WriteInt(data, e.StorageType);
            WriteInt(data, (int)e.Offset);
            WriteInt(data, e.Compressed);
            WriteInt(data, e.Decompressed);
            WriteInt(data, 0); // hash
            data.Write(new byte[8]); // file time
            WriteInt(data, e.PartCount);
            WriteInt(data, e.FirstPart);
            WriteInt(data, files[i].Name.Length + 1);
            WriteInt(data, nameOffsets[i]);
        }

        var bytesOut = data.ToArray();
        var header = bytesOut.AsSpan(0, 28);
        BinaryPrimitives.WriteInt32LittleEndian(header, ArcReader.Magic);
        BinaryPrimitives.WriteInt32LittleEndian(header[4..], ArcReader.SupportedVersion);
        BinaryPrimitives.WriteInt32LittleEndian(header[8..], files.Length);
        BinaryPrimitives.WriteInt32LittleEndian(header[12..], parts.Count);
        BinaryPrimitives.WriteInt32LittleEndian(header[16..], partTableSize);
        BinaryPrimitives.WriteInt32LittleEndian(header[20..], nameTableSize);
        BinaryPrimitives.WriteInt32LittleEndian(header[24..], partTableOffset);
        return _folder.CreateFile($"test{Guid.NewGuid():N}.arc", bytesOut);
    }

    #endregion

    #region .arz

    [Fact]
    public void Arz_ReadsTheFieldsOfEveryRecord()
    {
        // The first record is the larger one: the pooled buffer then holds old bytes past the second record's end.
        var path = WriteArz(
            ("records/items/a.dbr", "Item", [
                (0, "levelRequirement", [50]),
                (2, "Class", [1]),           // string index 1 = "ArmorProtective_Head"
                (1, "offensivePhysicalMin", [BitConverter.SingleToInt32Bits(12.5f)]),
                (0, "unsetValue", [0]),      // a single 0 is unset: left out
                (0, "skillLevels", [1, 2, 3, 4, 5, 6])
            ]),
            ("records/items/b.dbr", "Item", [(3, "isTwoHanded", [1])]));

        var records = ArzReader.ReadRecords(path);

        Assert.Equal(["records/items/a.dbr", "records/items/b.dbr"], records.Select(r => r.Name));
        var a = records[0];
        Assert.Equal(["levelRequirement", "Class", "offensivePhysicalMin", "skillLevels"], a.Fields.Select(f => f.Name));
        Assert.Equal("ArmorProtective_Head", a.GetString("Class"));
        Assert.Equal(50, a.Fields[0].Values[0]);
        Assert.Equal(12.5f, a.Fields[2].Values[0]);
        Assert.Equal([1, 2, 3, 4, 5, 6], a.Fields[3].Values.Cast<int>());

        var b = Assert.Single(records[1].Fields);
        Assert.Equal("isTwoHanded", b.Name);
        Assert.Equal(true, b.Values[0]);
    }

    [Fact]
    public void Arz_ReadsOnlyIncludedRecords()
    {
        var path = WriteArz(
            ("records/items/a.dbr", "Item", [(0, "levelRequirement", [1])]),
            ("records/skills/b.dbr", "Skill", [(0, "skillMaxLevel", [12])]));

        var records = ArzReader.ReadRecords(path, name => name.StartsWith("records/skills/", StringComparison.Ordinal));

        Assert.Equal("records/skills/b.dbr", Assert.Single(records).Name);
        Assert.Equal(12, records[0].Fields[0].Values[0]);
    }

    /// <summary>A version 3 .arz database with LZ4-compressed records; field values are raw int32 bits.</summary>
    private string WriteArz(params (string Name, string Type, (short Type, string Name, int[] Values)[] Fields)[] records)
    {
        var strings = new List<string> { "", "ArmorProtective_Head" };
        int Index(string s)
        {
            var i = strings.IndexOf(s);
            if (i >= 0)
                return i;
            strings.Add(s);
            return strings.Count - 1;
        }

        var nameIndexes = records.Select(r => Index(r.Name)).ToList();
        var blocks = new List<(byte[] Compressed, int Size)>();
        foreach (var record in records)
        {
            using var raw = new MemoryStream();
            foreach (var (type, name, values) in record.Fields)
            {
                var header = new byte[8];
                BinaryPrimitives.WriteInt16LittleEndian(header, type);
                BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(2), (ushort)values.Length);
                BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(4), Index(name));
                raw.Write(header);
                foreach (var value in values)
                    WriteInt(raw, value);
            }

            var plain = raw.ToArray();
            var target = new byte[LZ4Codec.MaximumOutputSize(plain.Length)];
            var length = LZ4Codec.Encode(plain, target);
            blocks.Add((target[..length], plain.Length));
        }

        using var file = new MemoryStream();
        file.Write(new byte[ArzReader.HeaderSize]);

        var dataOffsets = new List<int>();
        foreach (var (compressed, _) in blocks)
        {
            dataOffsets.Add((int)file.Position - ArzReader.HeaderSize);
            file.Write(compressed);
        }

        var recordTableStart = (int)file.Position;
        for (var i = 0; i < records.Length; i++)
        {
            WriteInt(file, nameIndexes[i]);
            WriteString(file, records[i].Type);
            WriteInt(file, dataOffsets[i]);
            WriteInt(file, blocks[i].Compressed.Length);
            WriteInt(file, blocks[i].Size);
            file.Write(new byte[8]);
        }

        var recordTableSize = (int)file.Position - recordTableStart;
        var stringTableStart = (int)file.Position;
        WriteInt(file, strings.Count);
        foreach (var s in strings)
            WriteString(file, s);
        var stringTableSize = (int)file.Position - stringTableStart;

        var bytes = file.ToArray();
        var span = bytes.AsSpan();
        BinaryPrimitives.WriteInt16LittleEndian(span[2..], ArzReader.SupportedVersion);
        BinaryPrimitives.WriteInt32LittleEndian(span[4..], recordTableStart);
        BinaryPrimitives.WriteInt32LittleEndian(span[8..], recordTableSize);
        BinaryPrimitives.WriteInt32LittleEndian(span[12..], records.Length);
        BinaryPrimitives.WriteInt32LittleEndian(span[16..], stringTableStart);
        BinaryPrimitives.WriteInt32LittleEndian(span[20..], stringTableSize);
        return _folder.CreateFile($"test{Guid.NewGuid():N}.arz", bytes);
    }

    private static void WriteString(Stream stream, string value)
    {
        WriteInt(stream, value.Length);
        stream.Write(Encoding.ASCII.GetBytes(value));
    }

    #endregion

    private static void WriteInt(Stream stream, int value)
    {
        Span<byte> bytes = stackalloc byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(bytes, value);
        stream.Write(bytes);
    }
}
