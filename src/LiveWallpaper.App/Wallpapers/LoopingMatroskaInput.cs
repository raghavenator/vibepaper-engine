using System.Buffers.Binary;
using System.IO;
using System.Runtime.InteropServices;
using LibVLCSharp.Shared;
using LiveWallpaper.App.Services;

namespace LiveWallpaper.App.Wallpapers;

/// <summary>
/// Feeds VLC a video that never ends, so it never has to restart (a restart is what causes a visible hitch).
///
/// Matroska (.mkv/.webm) makes this easy. A file is a short header followed by "clusters" of frames, and each
/// cluster starts with one timestamp that all its frames are relative to:
///   header | cluster 0.0s | cluster 1.0s | ... | cluster 7.0s
/// We send the header once, then the clusters over and over, adding the video's length to the timestamps on
/// every pass: 0.0s ... 7.0s, 8.0s ... 15.0s, and so on. The frames themselves are passed through untouched.
///
/// To VLC this looks like one enormous file. Every pass has the same size in bytes, so what belongs at any
/// position can be calculated, and nothing needs to be kept in memory. Being able to seek matters even though we
/// never do: VLC treats an input that can't as a live broadcast, and races through it instead of pacing itself.
/// </summary>
internal sealed class LoopingMatroskaInput : MediaInput
{
    // Matroska element ids, from the specification.
    private const uint EbmlHeader = 0x1A45DFA3, Segment = 0x18538067, Info = 0x1549A966, TimestampScale = 0x2AD7B1,
        Tracks = 0x1654AE6B, Cluster = 0x1F43B675, ClusterTimestamp = 0xE7, SimpleBlock = 0xA3, BlockGroup = 0xA0, Block = 0xA1;

    /// <summary>Size of the rebuilt start of a cluster: id 4, size 8, then the timestamp's id 1, size 1, value 8.</summary>
    private const int ClusterStartSize = 22;

    /// <param name="FramesStart">File position just after the cluster's timestamp.</param>
    private sealed record ClusterEntry(long Timestamp, long FramesStart, long End)
    {
        public long SizeInStream => ClusterStartSize + End - FramesStart;
    }

    private readonly FileStream _file;
    private readonly List<ClusterEntry> _clusters = [];
    private readonly byte[] _header;
    private readonly double _loopLength; // in the file's own time unit, normally milliseconds

    private readonly long[] _clusterOffsets; // where each cluster starts within a pass
    private readonly long _passSize;         // bytes in one pass over all clusters
    private long _position;                  // in the endless stream

    /// <exception cref="InvalidDataException">Not a Matroska file, or one that can't be looped this way.</exception>
    public LoopingMatroskaInput(string path)
    {
        CanSeek = true;
        _file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, 1 << 16);
        try
        {
            (_header, _loopLength) = Scan();
            _clusterOffsets = new long[_clusters.Count];
            for (int i = 0; i < _clusters.Count; i++)
            {
                _clusterOffsets[i] = _passSize;
                _passSize += _clusters[i].SizeInStream;
            }
        }
        catch (Exception ex)
        {
            _file.Dispose();
            if (ex is EndOfStreamException)
                throw new InvalidDataException("The file is cut off.", ex);
            throw;
        }
    }

    // ---- Called by VLC, on its own thread ------------------------------------------------------

    public override bool Open(out ulong size)
    {
        size = ulong.MaxValue; // "unknown"
        _position = 0;
        return true;
    }

    public override bool Seek(ulong offset)
    {
        _position = (long)offset;
        return true;
    }

    public override int Read(IntPtr buffer, uint length)
    {
        try
        {
            var chunk = new byte[Math.Min(length, 1 << 16)];
            int count = ReadAt(_position, chunk);
            Marshal.Copy(chunk, 0, buffer, count);
            _position += count;
            return count;
        }
        catch (Exception ex) // must not escape into native code
        {
            Log.Write($"Reading the video failed: {ex.Message}");
            return -1;
        }
    }

    public override void Close() { }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            _file.Dispose();
        base.Dispose(disposing);
    }

    /// <summary>Reads from the endless stream: the header, then pass after pass of clusters.</summary>
    private int ReadAt(long position, Span<byte> target)
    {
        if (position < _header.Length)
            return CopyPart(_header, position, target);

        var (pass, offset) = Math.DivRem(position - _header.Length, _passSize);
        int index = Array.BinarySearch(_clusterOffsets, offset);
        if (index < 0)
            index = ~index - 1; // not the start of a cluster, so it's inside the one before
        var cluster = _clusters[index];
        offset -= _clusterOffsets[index];

        if (offset < ClusterStartSize)
            return CopyPart(BuildClusterStart(cluster, pass), offset, target);

        _file.Position = cluster.FramesStart + offset - ClusterStartSize;
        int count = (int)Math.Min(target.Length, cluster.End - _file.Position);
        _file.ReadExactly(target[..count]);
        return count;
    }

    private byte[] BuildClusterStart(ClusterEntry cluster, long pass)
    {
        var start = new byte[ClusterStartSize];
        BinaryPrimitives.WriteUInt32BigEndian(start, Cluster);
        WriteSize(start.AsSpan(4), cluster.SizeInStream - 12); // everything after this size field
        start[12] = (byte)ClusterTimestamp;
        start[13] = 0x88; // "8 bytes follow"
        BinaryPrimitives.WriteInt64BigEndian(start.AsSpan(14), cluster.Timestamp + (long)Math.Round(pass * _loopLength));
        return start;
    }

    private static int CopyPart(byte[] source, long from, Span<byte> target)
    {
        int count = (int)Math.Min(target.Length, source.Length - from);
        source.AsSpan((int)from, count).CopyTo(target);
        return count;
    }

    // ---- Reading the file's structure, once ----------------------------------------------------

    private (byte[] Header, double LoopLength) Scan()
    {
        var (id, size) = ReadElement();
        if (id != EbmlHeader)
            throw new InvalidDataException("Not a Matroska file.");
        var ebml = ReadBytes(size);

        (id, size) = ReadElement();
        if (id != Segment)
            throw new InvalidDataException("No segment found.");
        long segmentEnd = size < 0 ? _file.Length : Math.Min(_file.Length, _file.Position + size);

        byte[]? tracks = null;
        byte[] scale = [0x0F, 0x42, 0x40]; // 1,000,000 ns = 1 ms, the default
        long first = long.MaxValue, last = long.MinValue, frames = 0;
        ulong? track = null;

        while (_file.Position < segmentEnd)
        {
            (id, size) = ReadElement();
            if (size < 0)
                throw new InvalidDataException("Live recordings without sizes aren't supported.");
            long end = _file.Position + size;
            switch (id)
            {
                case Info:
                    while (_file.Position < end)
                    {
                        var (child, childSize) = ReadElement();
                        if (child == TimestampScale) scale = ReadBytes(childSize);
                        else _file.Position += childSize;
                    }
                    break;
                case Tracks:
                    tracks = ReadBytes(size);
                    break;
                case Cluster:
                    ScanCluster(end);
                    break;
            }
            _file.Position = end;
        }

        if (tracks is null || _clusters.Count == 0 || frames < 2)
            throw new InvalidDataException("No video frames found.");

        // From the first frame to the last, plus the time the last frame itself stays on screen.
        double length = (last - first) * (double)frames / (frames - 1);

        // The original Info holds a duration, which would be wrong now, so write a minimal one.
        using var header = new MemoryStream();
        WriteElement(header, EbmlHeader, ebml);
        header.Write([0x18, 0x53, 0x80, 0x67, 0x01, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF]); // Segment, size unknown
        using var info = new MemoryStream();
        WriteElement(info, TimestampScale, scale);
        WriteElement(info, 0x4D80, "Vibepaper"u8.ToArray()); // MuxingApp and WritingApp are mandatory
        WriteElement(info, 0x5741, "Vibepaper"u8.ToArray());
        WriteElement(header, Info, info.ToArray());
        WriteElement(header, Tracks, tracks);
        return (header.ToArray(), length);

        void ScanCluster(long end)
        {
            long timestamp = -1;
            while (_file.Position < end)
            {
                var (child, childSize) = ReadElement();
                long childEnd = _file.Position + childSize;
                if (child == ClusterTimestamp)
                {
                    timestamp = 0;
                    foreach (byte b in ReadBytes(childSize))
                        timestamp = timestamp << 8 | b;
                    _clusters.Add(new ClusterEntry(timestamp, childEnd, end));
                }
                else if (child is SimpleBlock or BlockGroup)
                {
                    if (timestamp < 0)
                        throw new InvalidDataException("Cluster without a leading timestamp.");
                    while (child == BlockGroup && _file.Position < childEnd)
                    {
                        (child, childSize) = ReadElement();
                        if (child != Block)
                        {
                            _file.Position += childSize;
                            child = BlockGroup;
                        }
                    }
                    if (child is SimpleBlock or Block)
                        CountFrame(timestamp);
                }
                _file.Position = childEnd;
            }
        }

        // Every block starts with its track number and a 16-bit time relative to the cluster.
        void CountFrame(long clusterTimestamp)
        {
            ulong number = ReadNumber(keepMarker: false, out _);
            track ??= number;
            var relative = ReadBytes(2);
            if (number != track)
                return; // audio or another stream
            long time = clusterTimestamp + BinaryPrimitives.ReadInt16BigEndian(relative);
            first = Math.Min(first, time);
            last = Math.Max(last, time);
            frames++;
        }
    }

    /// <summary>Reads an element's id and size. Size is -1 when the file says "unknown".</summary>
    private (uint Id, long Size) ReadElement()
    {
        uint id = (uint)ReadNumber(keepMarker: true, out _);
        ulong size = ReadNumber(keepMarker: false, out int bytes);
        return (id, size == (1UL << (7 * bytes)) - 1 ? -1 : (long)size);
    }

    /// <summary>Matroska's variable-length number: the count of leading zero bits says how many bytes follow.</summary>
    private ulong ReadNumber(bool keepMarker, out int bytes)
    {
        int firstByte = _file.ReadByte();
        if (firstByte < 0)
            throw new EndOfStreamException();
        if (firstByte == 0)
            throw new InvalidDataException("Damaged element.");
        bytes = 1;
        int marker = 0x80;
        while ((firstByte & marker) == 0)
        {
            marker >>= 1;
            bytes++;
        }
        ulong value = (ulong)(keepMarker ? firstByte : firstByte & ~marker);
        for (int i = 1; i < bytes; i++)
        {
            int next = _file.ReadByte();
            if (next < 0)
                throw new EndOfStreamException();
            value = value << 8 | (uint)next;
        }
        return value;
    }

    private byte[] ReadBytes(long count)
    {
        if (count is < 0 or > 16 * 1024 * 1024)
            throw new InvalidDataException("Damaged element.");
        var bytes = new byte[count];
        _file.ReadExactly(bytes);
        return bytes;
    }

    private static void WriteElement(Stream output, uint id, byte[] content)
    {
        Span<byte> start = stackalloc byte[12];
        BinaryPrimitives.WriteUInt32BigEndian(start, id);
        int skip = id > 0xFFFFFF ? 0 : id > 0xFFFF ? 1 : id > 0xFF ? 2 : 3;
        WriteSize(start[4..], content.Length);
        output.Write(start[skip..]);
        output.Write(content);
    }

    private static void WriteSize(Span<byte> target, long size)
    {
        BinaryPrimitives.WriteInt64BigEndian(target, size);
        target[0] = 0x01; // "this size takes 8 bytes"
    }
}
