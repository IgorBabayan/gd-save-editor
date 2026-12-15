using System.Buffers.Binary;
using System.Text;
using GD.SaveEditor.Services.GameData.Archives;
using GD.SaveEditor.Services.GameData.Waypoints;
using GD.SaveEditor.Tests.Support;
using K4os.Compression.LZ4;

namespace GD.SaveEditor.Tests.GameData;

public sealed class WorldRiftGateReaderTests : IDisposable
{
    private readonly TempFolder _folder = new();

    public void Dispose() => _folder.Dispose();

    [Fact]
    public void Read_FindsTheGatesOfAWorldMapLargerThan2GB()
    {
        // Fangs of Asterkarn: the map unpacks to more than an int (and one array) can hold.
        const int fillerSize = 16 * 1024 * 1024;
        const int fillerCount = 130;
        var path = WriteLevels(new byte[fillerSize], fillerCount, Table(2));

        var progress = new Reports();
        var gates = WorldRiftGateReader.Read(path, progress);

        Assert.Equal([Gate(0), Gate(1)], gates);
        Assert.Equal(progress.Values.Order(), progress.Values);
        Assert.InRange(progress.Values[0], 0.001, 0.1);
        Assert.Equal(1, progress.Values[^1]);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-10)] // the header is split between two windows
    [InlineData(-60)] // the table is split between two windows
    [InlineData(5)]
    public void ReadMap_FindsATableAtTheEdgeOfTheWindow(int offset)
    {
        var map = new byte[WorldRiftGateReader.WindowSize + offset + 4096];
        Table(3).CopyTo(map, WorldRiftGateReader.WindowSize + offset);

        Assert.Equal([Gate(0), Gate(1), Gate(2)], WorldRiftGateReader.ReadMap(new MemoryStream(map)));
    }

    [Fact]
    public void ReadMap_SkipsATableThatCannotBeRead()
    {
        byte[] map = [.. Table(0), .. new byte[100], .. Table(1)];

        Assert.Equal([Gate(0)], WorldRiftGateReader.ReadMap(new MemoryStream(map)));
    }

    [Fact]
    public void ReadMap_ReportsAMissingOrCutOffTable()
    {
        var missing = Assert.Throws<InvalidDataException>(() => WorldRiftGateReader.ReadMap(new MemoryStream(new byte[100])));
        Assert.Contains("has no", missing.Message);

        var cutOff = Assert.Throws<InvalidDataException>(() => WorldRiftGateReader.ReadMap(new MemoryStream(Table(1, declared: 2))));
        Assert.Contains("past the end", cutOff.Message);
    }

    [Fact]
    public void ReadMap_StopsWhenCancelled() =>
        Assert.Throws<OperationCanceledException>(() =>
            WorldRiftGateReader.ReadMap(new MemoryStream(Table(1)), cancellationToken: new CancellationToken(canceled: true)));

    private sealed class Reports : IProgress<double>
    {
        public List<double> Values { get; } = [];

        public void Report(double value) => Values.Add(value);
    }

    private static WorldRiftGate Gate(int index) =>
        new(Convert.ToHexStringLower(Uid(index)), $"records/level art/gate{index}.dbr");

    private static byte[] Uid(int index) => [.. Enumerable.Range(0, 16).Select(i => (byte)(index * 16 + i))];

    /// <summary>A rift gate table; <paramref name="declared"/> is the number of gates it claims to have.</summary>
    private static byte[] Table(int count, int? declared = null)
    {
        using var table = new MemoryStream();
        WriteInt(table, 0);
        WriteInt(table, 3);
        WriteString(table, "- World Riftgates");
        WriteString(table, "Riftgates");
        WriteInt(table, declared ?? count);
        for (var i = 0; i < count; i++)
        {
            table.Write(Uid(i));
            WriteString(table, Gate(i).RecordPath);
            table.Write(new byte[28]);
        }

        return table.ToArray();
    }

    /// <summary>
    /// A <c>Levels.arc</c> whose <c>world001.map</c> is <paramref name="filler"/> repeated, then
    /// <paramref name="end"/>. The repeats share one compressed part, so a huge map is a small file.
    /// </summary>
    private string WriteLevels(byte[] filler, int fillerCount, byte[] end)
    {
        var target = new byte[LZ4Codec.MaximumOutputSize(filler.Length)];
        var compressed = target.AsSpan(0, LZ4Codec.Encode(filler, target));
        var name = "world001.map\0"u8;

        using var file = new MemoryStream();
        file.Write(new byte[28]);
        var fillerOffset = (int)file.Position;
        file.Write(compressed);
        var endOffset = (int)file.Position;
        file.Write(end);

        var partTableOffset = (int)file.Position;
        for (var i = 0; i < fillerCount; i++)
        {
            WriteInt(file, fillerOffset);
            WriteInt(file, compressed.Length);
            WriteInt(file, filler.Length);
        }

        WriteInt(file, endOffset);
        WriteInt(file, end.Length);
        WriteInt(file, end.Length);
        file.Write(name);

        WriteInt(file, 3); // storage type
        WriteInt(file, fillerOffset);
        WriteInt(file, partTableOffset - fillerOffset);
        WriteInt(file, unchecked((int)(uint)((long)filler.Length * fillerCount + end.Length)));
        file.Write(new byte[12]); // hash, file time
        WriteInt(file, fillerCount + 1);
        WriteInt(file, 0);
        WriteInt(file, name.Length);
        WriteInt(file, 0);

        var bytes = file.ToArray();
        var header = bytes.AsSpan(0, 28);
        BinaryPrimitives.WriteInt32LittleEndian(header, ArcReader.Magic);
        BinaryPrimitives.WriteInt32LittleEndian(header[4..], ArcReader.SupportedVersion);
        BinaryPrimitives.WriteInt32LittleEndian(header[8..], 1);
        BinaryPrimitives.WriteInt32LittleEndian(header[12..], fillerCount + 1);
        BinaryPrimitives.WriteInt32LittleEndian(header[16..], (fillerCount + 1) * 12);
        BinaryPrimitives.WriteInt32LittleEndian(header[20..], name.Length);
        BinaryPrimitives.WriteInt32LittleEndian(header[24..], partTableOffset);
        return _folder.CreateFile("Levels.arc", bytes);
    }

    private static void WriteString(Stream stream, string value)
    {
        WriteInt(stream, value.Length);
        stream.Write(Encoding.ASCII.GetBytes(value));
    }

    private static void WriteInt(Stream stream, int value)
    {
        Span<byte> bytes = stackalloc byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(bytes, value);
        stream.Write(bytes);
    }
}
