using System;
using System.Buffers.Binary;
using System.IO;
using System.IO.Compression;
using System.Threading;

namespace Day8.Launcher
{
    /// <summary>
    /// Unpacks a world's height map that a Day8Core server sends packed (manifest "packed": "dtm16", from packed/&lt;sha256&gt;;
    /// the format is day8-core's Content/HeightMapPack.cs): each 16-bit height as its difference from left + above -
    /// above-left, per band of rows the high bytes of those differences and then their low bytes, in one gzip stream. An 8k
    /// world's height map comes as about 35 MB instead of 77 MB gzipped. The caller checks the result against the file's
    /// SHA-256, so only the exact file is ever kept.
    /// </summary>
    public static class HeightMapUnpacker
    {
        public const string Format = "dtm16";
        public const int HeaderSize = 17;
        public const int MaxSide = 16384;
        /// <summary>Rows per band: Day8Core packs 128. More would only cost memory, twice the width for every row.</summary>
        public const int MaxBand = 128;

        /// <summary>Whether this launcher can unpack a file the server sends in this format.</summary>
        public static bool Knows(string format) => format == Format;

        /// <summary>Unpacks a packed height map (read from its current position) into dst; InvalidDataException when it is not one.</summary>
        public static void Unpack(Stream packed, Stream dst, CancellationToken ct = default)
        {
            var header = new byte[HeaderSize];
            ReadFull(packed, header, header.Length);
            if (header[0] != 'D' || header[1] != '8' || header[2] != 'H' || header[3] != 'M') throw new InvalidDataException("not a packed height map");
            if (header[4] != 1) throw new InvalidDataException($"packed height map version {header[4]} is not known here");
            int width = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(5)), height = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(9)),
                band = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(13));
            if (width < 1 || height < 1 || width > MaxSide || height > MaxSide || band < 1 || band > MaxBand) throw new InvalidDataException("packed height map of a wrong size");
            var above = new ushort[width];
            var row = new ushort[width];
            var hi = new byte[band * width];
            var lo = new byte[band * width];
            var raw = new byte[width * 2];
            using var z = new GZipStream(packed, CompressionMode.Decompress, true);
            for (var y0 = 0; y0 < height; y0 += band)
            {
                ct.ThrowIfCancellationRequested();
                var rows = Math.Min(band, height - y0);
                ReadFull(z, hi, rows * width);
                ReadFull(z, lo, rows * width);
                for (var r = 0; r < rows; r++)
                {
                    var y = y0 + r;
                    var o = r * width;
                    for (var x = 0; x < width; x++)
                    {
                        // the neighbours' prediction: left + above - above-left; the left one on the first row, the one above in the first column
                        var p = y == 0 ? (x == 0 ? 0 : row[x - 1]) : x == 0 ? above[0] : row[x - 1] + above[x] - above[x - 1];
                        var e = hi[o + x] << 8 | lo[o + x];
                        var v = (ushort)(p + ((e >> 1) ^ -(e & 1)));
                        row[x] = v;
                        raw[2 * x] = (byte)v;
                        raw[2 * x + 1] = (byte)(v >> 8);
                    }
                    dst.Write(raw, 0, raw.Length);
                    (above, row) = (row, above);
                }
            }
            if (z.Read(raw, 0, 1) != 0) throw new InvalidDataException("packed height map: more data than its size");
        }

        private static void ReadFull(Stream s, byte[] buf, int count)
        {
            var have = 0;
            while (have < count)
            {
                var n = s.Read(buf, have, count - have);
                if (n <= 0) throw new InvalidDataException("packed height map: the data ends early");
                have += n;
            }
        }
    }
}
