using System.IO.Compression;
using System.Text;

namespace AITool.ImageEditor.Core;

/// <summary>
/// Adobe Photoshop PSD (and basic PSB) read/write.
///
/// Reading supports 8/16-bit RGB, grayscale, indexed and CMYK documents,
/// raw / PackBits RLE / ZIP channel compression, layer names (Unicode),
/// opacity, visibility, blend modes and offsets. Layer groups are flattened
/// (their member layers are kept), masks and adjustment-layer parameters are
/// ignored (cached pixels are used). When a file has no layer data the merged
/// composite becomes a single layer.
///
/// Writing produces an 8-bit RGB PSD with one record per layer (alpha, R, G, B
/// channels, RLE compressed), Unicode layer names, and a merged composite.
/// </summary>
public static class PsdFile
{
    public const string Extension = ".psd";

    // ---------------- public API ----------------

    public static Document Load(Stream stream)
    {
        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        var reader = new Reader(buffer.ToArray());
        return reader.ReadDocument();
    }

    public static void Save(Document doc, Stream stream)
    {
        var writer = new Writer(doc);
        var bytes = writer.WriteDocument();
        stream.Write(bytes, 0, bytes.Length);
    }

    // ---------------- shared helpers ----------------

    private static string BlendKey(BlendMode mode) => mode switch
    {
        BlendMode.Multiply => "mul ",
        BlendMode.Screen => "scrn",
        BlendMode.Overlay => "over",
        BlendMode.Darken => "dark",
        BlendMode.Lighten => "lite",
        _ => "norm",
    };

    private static BlendMode ParseBlendKey(string key) => key switch
    {
        "mul " => BlendMode.Multiply,
        "scrn" => BlendMode.Screen,
        "over" => BlendMode.Overlay,
        "dark" => BlendMode.Darken,
        "lite" => BlendMode.Lighten,
        _ => BlendMode.Normal,
    };

    /// <summary>PackBits-encodes one row.</summary>
    internal static byte[] PackBitsEncode(ReadOnlySpan<byte> row)
    {
        var output = new List<byte>(row.Length + row.Length / 128 + 2);
        var i = 0;
        while (i < row.Length)
        {
            // Count a run of identical bytes.
            var run = 1;
            while (i + run < row.Length && row[i + run] == row[i] && run < 128)
                run++;
            if (run >= 3)
            {
                output.Add((byte)(257 - run));
                output.Add(row[i]);
                i += run;
                continue;
            }
            // Literal run until a repeat of 3+ starts or 128 bytes collected.
            var start = i;
            i += run;
            while (i < row.Length && i - start < 128)
            {
                if (i + 2 < row.Length && row[i] == row[i + 1] && row[i] == row[i + 2])
                    break;
                i++;
            }
            var count = i - start;
            output.Add((byte)(count - 1));
            for (var j = start; j < i; j++)
                output.Add(row[j]);
        }
        return output.ToArray();
    }

    /// <summary>PackBits-decodes into exactly <paramref name="expected"/> bytes.</summary>
    internal static void PackBitsDecode(ReadOnlySpan<byte> data, Span<byte> destination)
    {
        var src = 0;
        var dst = 0;
        while (src < data.Length && dst < destination.Length)
        {
            var header = (sbyte)data[src++];
            if (header >= 0)
            {
                var count = Math.Min(header + 1, destination.Length - dst);
                count = Math.Min(count, data.Length - src);
                data.Slice(src, count).CopyTo(destination.Slice(dst, count));
                src += header + 1;
                dst += count;
            }
            else if (header != -128)
            {
                if (src >= data.Length) break;
                var value = data[src++];
                var count = Math.Min(1 - header, destination.Length - dst);
                destination.Slice(dst, count).Fill(value);
                dst += count;
            }
        }
    }

    // ---------------- writer ----------------

    private sealed class Writer
    {
        private readonly Document _doc;
        private readonly MemoryStream _stream = new();

        public Writer(Document doc) => _doc = doc;

        private void U8(int value) => _stream.WriteByte((byte)value);
        private void U16(int value)
        {
            _stream.WriteByte((byte)(value >> 8));
            _stream.WriteByte((byte)value);
        }
        private void I16(int value) => U16(value & 0xFFFF);
        private void U32(long value)
        {
            _stream.WriteByte((byte)(value >> 24));
            _stream.WriteByte((byte)(value >> 16));
            _stream.WriteByte((byte)(value >> 8));
            _stream.WriteByte((byte)value);
        }
        private void I32(int value) => U32(value);
        private void Ascii(string text)
        {
            foreach (var c in text) _stream.WriteByte((byte)c);
        }
        private void Bytes(byte[] bytes) => _stream.Write(bytes, 0, bytes.Length);
        private void PadEven(long length)
        {
            if ((length & 1) != 0) U8(0);
        }

        /// <summary>Extracts one channel plane (0=R,1=G,2=B,3=A) from BGRA pixels.</summary>
        private static byte[] Plane(byte[] bgra, int width, int height, int channel)
        {
            var plane = new byte[width * height];
            var offset = channel switch { 0 => 2, 1 => 1, 2 => 0, _ => 3 };
            for (var i = 0; i < plane.Length; i++)
                plane[i] = bgra[i * 4 + offset];
            return plane;
        }

        /// <summary>
        /// Encodes one channel plane as PSD channel data (compression word +
        /// payload). Falls back to raw when an RLE row would overflow the
        /// 16-bit row-length table.
        /// </summary>
        private static byte[] EncodeChannel(byte[] plane, int width, int height)
        {
            var rows = new byte[height][];
            var total = 0;
            for (var y = 0; y < height; y++)
            {
                rows[y] = PackBitsEncode(plane.AsSpan(y * width, width));
                if (rows[y].Length > 0xFFFF)
                {
                    var raw = new byte[2 + plane.Length];
                    plane.CopyTo(raw, 2);
                    return raw; // compression 0
                }
                total += rows[y].Length;
            }
            var data = new byte[2 + height * 2 + total];
            data[1] = 1; // compression: RLE
            var pos = 2;
            foreach (var row in rows)
            {
                data[pos++] = (byte)(row.Length >> 8);
                data[pos++] = (byte)row.Length;
            }
            foreach (var row in rows)
            {
                row.CopyTo(data, pos);
                pos += row.Length;
            }
            return data;
        }

        public byte[] WriteDocument()
        {
            // Header: RGBA, 8-bit, RGB color mode.
            Ascii("8BPS");
            U16(1); // version
            for (var i = 0; i < 6; i++) U8(0);
            U16(4); // channels (R, G, B, alpha)
            U32(_doc.Height);
            U32(_doc.Width);
            U16(8); // depth
            U16(3); // color mode: RGB

            U32(0); // color mode data

            WriteImageResources();
            WriteLayerAndMask();
            WriteMergedImageData();
            return _stream.ToArray();
        }

        private void WriteImageResources()
        {
            // Resolution info block (1005) at 72 dpi.
            var block = new MemoryStream();
            void BlockU16(int v) { block.WriteByte((byte)(v >> 8)); block.WriteByte((byte)v); }
            void BlockU32(long v)
            {
                block.WriteByte((byte)(v >> 24)); block.WriteByte((byte)(v >> 16));
                block.WriteByte((byte)(v >> 8)); block.WriteByte((byte)v);
            }
            foreach (var c in "8BIM") block.WriteByte((byte)c);
            BlockU16(1005);
            block.WriteByte(0); block.WriteByte(0); // empty Pascal name, padded even
            BlockU32(16);
            BlockU32(72 << 16); BlockU16(1); BlockU16(1);
            BlockU32(72 << 16); BlockU16(1); BlockU16(1);

            var bytes = block.ToArray();
            U32(bytes.Length);
            Bytes(bytes);
        }

        private void WriteLayerAndMask()
        {
            // Encode every layer's channels up front (alpha, R, G, B).
            var encoded = new List<byte[][]>();
            foreach (var layer in _doc.Layers)
            {
                var channels = new byte[4][];
                channels[0] = EncodeChannel(Plane(layer.Pixels, layer.Width, layer.Height, 3),
                    layer.Width, layer.Height);
                for (var c = 0; c < 3; c++)
                    channels[c + 1] = EncodeChannel(Plane(layer.Pixels, layer.Width, layer.Height, c),
                        layer.Width, layer.Height);
                encoded.Add(channels);
            }

            var section = new MemoryStream();
            var outer = _stream;
            // Build into a scratch stream so lengths can be prefixed.
            var scratch = new Writer(_doc);
            scratch.WriteLayerInfo(encoded);
            var layerInfo = scratch._stream.ToArray();

            void SectionU32(long v)
            {
                section.WriteByte((byte)(v >> 24)); section.WriteByte((byte)(v >> 16));
                section.WriteByte((byte)(v >> 8)); section.WriteByte((byte)v);
            }
            // Layer info length is rounded up to an even number of bytes.
            var paddedLayerInfoLength = layerInfo.Length + (layerInfo.Length & 1);
            SectionU32(paddedLayerInfoLength);
            section.Write(layerInfo, 0, layerInfo.Length);
            if ((layerInfo.Length & 1) != 0) section.WriteByte(0);
            SectionU32(0); // global layer mask info
            var sectionBytes = section.ToArray();

            U32(sectionBytes.Length + (sectionBytes.Length & 1));
            Bytes(sectionBytes);
            PadEven(sectionBytes.Length);
            _ = outer;
        }

        private void WriteLayerInfo(List<byte[][]> encoded)
        {
            // Negative count: the merged image's first alpha channel holds
            // transparency for the composite.
            I16(-_doc.Layers.Count);

            for (var i = 0; i < _doc.Layers.Count; i++)
            {
                var layer = _doc.Layers[i];
                I32(layer.OffsetY);
                I32(layer.OffsetX);
                I32(layer.OffsetY + layer.Height);
                I32(layer.OffsetX + layer.Width);
                U16(4); // channel count
                var ids = new[] { -1, 0, 1, 2 };
                for (var c = 0; c < 4; c++)
                {
                    I16(ids[c]);
                    U32(encoded[i][c].Length);
                }
                Ascii("8BIM");
                Ascii(BlendKey(layer.Blend));
                U8((int)Math.Round(Math.Clamp(layer.Opacity, 0, 1) * 255));
                U8(0); // clipping
                U8(8 | (layer.Visible ? 0 : 2)); // flags
                U8(0); // filler

                var extra = BuildExtraData(layer);
                U32(extra.Length);
                Bytes(extra);
            }

            foreach (var channels in encoded)
                foreach (var channel in channels)
                    Bytes(channel);
        }

        private byte[] BuildExtraData(Layer layer)
        {
            var extra = new MemoryStream();
            void ExtraU32(long v)
            {
                extra.WriteByte((byte)(v >> 24)); extra.WriteByte((byte)(v >> 16));
                extra.WriteByte((byte)(v >> 8)); extra.WriteByte((byte)v);
            }

            ExtraU32(0); // layer mask data

            // Blending ranges: composite + 4 channels, full range.
            ExtraU32(40);
            for (var i = 0; i < 5; i++)
            {
                extra.Write(new byte[] { 0, 0, 255, 255, 0, 0, 255, 255 }, 0, 8);
            }

            // Pascal name (ASCII fallback), padded to a multiple of 4.
            var asciiName = new string(layer.Name.Select(c => c < 128 ? c : '_').ToArray());
            if (asciiName.Length > 255) asciiName = asciiName[..255];
            var nameFieldLength = (1 + asciiName.Length + 3) / 4 * 4;
            extra.WriteByte((byte)asciiName.Length);
            foreach (var c in asciiName) extra.WriteByte((byte)c);
            for (var i = 1 + asciiName.Length; i < nameFieldLength; i++)
                extra.WriteByte(0);

            // Unicode name block ('luni').
            foreach (var c in "8BIM") extra.WriteByte((byte)c);
            foreach (var c in "luni") extra.WriteByte((byte)c);
            var unicode = Encoding.BigEndianUnicode.GetBytes(layer.Name);
            ExtraU32(4 + unicode.Length);
            ExtraU32(layer.Name.Length);
            extra.Write(unicode, 0, unicode.Length);
            if (((4 + unicode.Length) & 1) != 0) extra.WriteByte(0);

            return extra.ToArray();
        }

        private void WriteMergedImageData()
        {
            var composite = _doc.Composite();
            var planes = new byte[4][];
            for (var c = 0; c < 4; c++)
                planes[c] = Plane(composite, _doc.Width, _doc.Height, c);

            var rows = new List<byte[]>();
            var rleOk = true;
            foreach (var plane in planes)
            {
                for (var y = 0; y < _doc.Height; y++)
                {
                    var row = PackBitsEncode(plane.AsSpan(y * _doc.Width, _doc.Width));
                    if (row.Length > 0xFFFF) rleOk = false;
                    rows.Add(row);
                }
            }

            if (!rleOk)
            {
                U16(0); // raw
                foreach (var plane in planes) Bytes(plane);
                return;
            }
            U16(1); // RLE
            foreach (var row in rows) U16(row.Length);
            foreach (var row in rows) Bytes(row);
        }
    }

    // ---------------- reader ----------------

    private sealed class Reader
    {
        private readonly byte[] _data;
        private int _pos;
        private bool _psb;
        private int _channels;
        private int _width;
        private int _height;
        private int _depth;
        private int _colorMode;
        private byte[]? _palette;

        public Reader(byte[] data) => _data = data;

        private int Remaining => _data.Length - _pos;

        private byte U8() => _pos < _data.Length ? _data[_pos++] : (byte)0;
        private int U16() => (U8() << 8) | U8();
        private int I16() => (short)U16();
        private long U32() => ((long)U8() << 24) | ((long)U8() << 16) | ((long)U8() << 8) | U8();
        private int I32() => (int)U32();
        private long U64() => (U32() << 32) | U32();
        private string Ascii(int count)
        {
            var text = Encoding.ASCII.GetString(_data, _pos, Math.Min(count, Remaining));
            _pos += count;
            return text;
        }
        private void Skip(long count) => _pos = (int)Math.Min(_data.Length, _pos + count);
        private byte[] ReadBytes(int count)
        {
            count = Math.Min(count, Remaining);
            var bytes = _data.AsSpan(_pos, count).ToArray();
            _pos += count;
            return bytes;
        }

        private sealed class LayerRecord
        {
            public int Top, Left, Bottom, Right;
            public List<(int Id, long Length)> Channels = new();
            public string BlendKey = "norm";
            public int Opacity = 255;
            public bool Visible = true;
            public string Name = "";
            public int SectionType; // lsct: 0 normal, 1/2 folder, 3 divider
            public Dictionary<int, byte[]> Planes = new();
            public int Width => Right - Left;
            public int Height => Bottom - Top;
        }

        public Document ReadDocument()
        {
            if (Ascii(4) != "8BPS")
                throw new InvalidDataException("PSDファイルではありません（8BPSシグネチャがありません）。");
            var version = U16();
            if (version is not (1 or 2))
                throw new InvalidDataException($"未対応のPSDバージョンです: {version}");
            _psb = version == 2;
            Skip(6);
            _channels = U16();
            _height = I32();
            _width = I32();
            _depth = U16();
            _colorMode = U16();
            if (_width < 1 || _height < 1)
                throw new InvalidDataException("PSDの画像サイズが不正です。");
            if (_depth is not (8 or 16))
                throw new InvalidDataException($"未対応のビット深度です: {_depth}（8/16のみ対応）");
            if (_colorMode is not (1 or 2 or 3 or 4))
                throw new InvalidDataException($"未対応のカラーモードです: {_colorMode}（RGB/グレースケール/インデックス/CMYKのみ対応）");

            var colorModeLength = U32();
            if (_colorMode == 2 && colorModeLength >= 768)
                _palette = ReadBytes((int)colorModeLength);
            else
                Skip(colorModeLength);

            var resourcesLength = U32();
            Skip(resourcesLength);

            var layers = ReadLayerAndMask();

            var doc = new Document(_width, _height);
            var usable = layers.Where(r => r.SectionType == 0 && r.Width > 0 && r.Height > 0).ToList();
            if (usable.Count > 0)
            {
                foreach (var record in usable)
                    doc.Layers.Add(ToLayer(record));
                doc.ActiveIndex = doc.Layers.Count - 1;
                return doc;
            }

            // No usable layers: fall back to the merged composite.
            var merged = ReadMergedImageData();
            doc.Layers.Add(new Layer("背景", _width, _height) { Pixels = merged });
            return doc;
        }

        private List<LayerRecord> ReadLayerAndMask()
        {
            var records = new List<LayerRecord>();
            var sectionLength = _psb ? U64() : U32();
            if (sectionLength <= 0) return records;
            var sectionEnd = Math.Min(_data.Length, _pos + sectionLength);

            var layerInfoLength = _psb ? U64() : U32();
            if (layerInfoLength > 0)
            {
                var layerInfoEnd = Math.Min(_data.Length, _pos + layerInfoLength);
                var count = Math.Abs(I16());
                for (var i = 0; i < count && _pos < layerInfoEnd; i++)
                    records.Add(ReadLayerRecord());
                foreach (var record in records)
                    ReadChannelData(record);
                _pos = (int)Math.Min(_data.Length, layerInfoEnd + (layerInfoLength & 1));
            }
            _pos = (int)sectionEnd;
            return records;
        }

        private LayerRecord ReadLayerRecord()
        {
            var record = new LayerRecord
            {
                Top = I32(),
                Left = I32(),
                Bottom = I32(),
                Right = I32(),
            };
            var channelCount = U16();
            for (var i = 0; i < channelCount; i++)
            {
                var id = I16();
                var length = _psb ? U64() : U32();
                record.Channels.Add((id, length));
            }
            Skip(4); // blend mode signature '8BIM'
            record.BlendKey = Ascii(4);
            record.Opacity = U8();
            U8(); // clipping
            var flags = U8();
            record.Visible = (flags & 2) == 0;
            U8(); // filler

            var extraLength = U32();
            var extraEnd = Math.Min(_data.Length, _pos + extraLength);
            var maskLength = U32();
            Skip(maskLength);
            var blendingLength = U32();
            Skip(blendingLength);

            // Pascal name, padded to a multiple of 4.
            var nameLength = U8();
            record.Name = Encoding.Latin1.GetString(ReadBytes(nameLength));
            var nameField = (1 + nameLength + 3) / 4 * 4;
            Skip(nameField - 1 - nameLength);

            // Additional layer info blocks.
            while (_pos + 12 <= extraEnd)
            {
                var signature = Ascii(4);
                if (signature is not ("8BIM" or "8B64"))
                {
                    _pos = (int)extraEnd;
                    break;
                }
                var key = Ascii(4);
                var length = _psb && key is "LMsk" or "Lr16" or "Lr32" or "Layr" or "Mt16"
                    or "Mt32" or "Mtrn" or "Alph" or "FMsk" or "lnk2" or "FEid" or "FXid" or "PxSD"
                    ? U64()
                    : U32();
                var blockEnd = Math.Min(extraEnd, _pos + length);
                if (key == "luni" && length >= 4)
                {
                    var charCount = (int)U32();
                    var bytes = ReadBytes(charCount * 2);
                    record.Name = Encoding.BigEndianUnicode.GetString(bytes);
                }
                else if (key is "lsct" or "lsdk" && length >= 4)
                {
                    record.SectionType = I32();
                }
                _pos = (int)Math.Min(extraEnd, blockEnd + (length & 1));
            }
            _pos = (int)extraEnd;
            return record;
        }

        private void ReadChannelData(LayerRecord record)
        {
            foreach (var (id, length) in record.Channels)
            {
                var dataEnd = Math.Min(_data.Length, _pos + length);
                if (length >= 2 && record.Width > 0 && record.Height > 0 && id >= -1)
                {
                    var compression = U16();
                    record.Planes[id] = DecodePlane(compression, record.Width, record.Height,
                        (int)(dataEnd - _pos));
                }
                _pos = (int)dataEnd;
            }
        }

        /// <summary>Decodes one channel plane to 8-bit samples.</summary>
        private byte[] DecodePlane(int compression, int width, int height, int available)
        {
            var bytesPerSample = _depth / 8;
            var raw = new byte[width * height * bytesPerSample];
            switch (compression)
            {
                case 0: // raw
                {
                    var bytes = ReadBytes(Math.Min(raw.Length, available));
                    bytes.CopyTo(raw, 0);
                    break;
                }
                case 1: // PackBits RLE with per-row byte counts
                {
                    var rowLengths = new int[height];
                    for (var y = 0; y < height; y++)
                        rowLengths[y] = _psb ? (int)U32() : U16();
                    var rowBytes = width * bytesPerSample;
                    for (var y = 0; y < height; y++)
                    {
                        var rowData = ReadBytes(rowLengths[y]);
                        PackBitsDecode(rowData, raw.AsSpan(y * rowBytes, rowBytes));
                    }
                    break;
                }
                case 2: // ZIP
                case 3: // ZIP with prediction
                {
                    var compressed = ReadBytes(available);
                    using var input = new MemoryStream(compressed);
                    using var zlib = new ZLibStream(input, CompressionMode.Decompress);
                    var read = 0;
                    while (read < raw.Length)
                    {
                        var n = zlib.Read(raw, read, raw.Length - read);
                        if (n == 0) break;
                        read += n;
                    }
                    if (compression == 3)
                        ApplyPrediction(raw, width, height);
                    break;
                }
                default:
                    Skip(available);
                    break;
            }

            if (_depth == 8) return raw;
            var result = new byte[width * height];
            for (var i = 0; i < result.Length; i++)
                result[i] = raw[i * 2]; // high byte of big-endian 16-bit sample
            return result;
        }

        private void ApplyPrediction(byte[] raw, int width, int height)
        {
            if (_depth == 8)
            {
                for (var y = 0; y < height; y++)
                {
                    var row = y * width;
                    for (var x = 1; x < width; x++)
                        raw[row + x] = (byte)(raw[row + x] + raw[row + x - 1]);
                }
            }
            else
            {
                for (var y = 0; y < height; y++)
                {
                    var row = y * width * 2;
                    for (var x = 1; x < width; x++)
                    {
                        var i = row + x * 2;
                        var value = ((raw[i] << 8) | raw[i + 1]) +
                                    ((raw[i - 2] << 8) | raw[i - 1]);
                        raw[i] = (byte)(value >> 8);
                        raw[i + 1] = (byte)value;
                    }
                }
            }
        }

        private Layer ToLayer(LayerRecord record)
        {
            var layer = new Layer(
                string.IsNullOrEmpty(record.Name) ? "レイヤー" : record.Name,
                record.Width, record.Height)
            {
                OffsetX = record.Left,
                OffsetY = record.Top,
                Opacity = record.Opacity / 255.0,
                Visible = record.Visible,
                Blend = ParseBlendKey(record.BlendKey),
            };
            FillPixels(layer.Pixels, record.Width, record.Height,
                id => record.Planes.TryGetValue(id, out var plane) ? plane : null);
            return layer;
        }

        /// <summary>Converts channel planes (by PSD channel ID) to BGRA pixels.</summary>
        private void FillPixels(byte[] bgra, int width, int height, Func<int, byte[]?> plane)
        {
            var count = width * height;
            byte Sample(byte[]? p, int i, byte fallback) =>
                p is not null && i < p.Length ? p[i] : fallback;

            var alpha = plane(-1);
            switch (_colorMode)
            {
                case 1: // grayscale (+alpha)
                {
                    var gray = plane(0);
                    for (var i = 0; i < count; i++)
                    {
                        var v = Sample(gray, i, 0);
                        bgra[i * 4] = bgra[i * 4 + 1] = bgra[i * 4 + 2] = v;
                        bgra[i * 4 + 3] = Sample(alpha, i, 255);
                    }
                    break;
                }
                case 2: // indexed
                {
                    var index = plane(0);
                    for (var i = 0; i < count; i++)
                    {
                        var idx = Sample(index, i, 0) * 3;
                        if (_palette is not null && idx + 2 < _palette.Length)
                        {
                            bgra[i * 4 + 2] = _palette[idx];
                            bgra[i * 4 + 1] = _palette[idx + 1];
                            bgra[i * 4] = _palette[idx + 2];
                        }
                        bgra[i * 4 + 3] = Sample(alpha, i, 255);
                    }
                    break;
                }
                case 4: // CMYK (stored inverted)
                {
                    var c = plane(0); var m = plane(1); var y = plane(2); var k = plane(3);
                    for (var i = 0; i < count; i++)
                    {
                        var ci = (255 - Sample(c, i, 255)) / 255.0;
                        var mi = (255 - Sample(m, i, 255)) / 255.0;
                        var yi = (255 - Sample(y, i, 255)) / 255.0;
                        var ki = (255 - Sample(k, i, 255)) / 255.0;
                        bgra[i * 4 + 2] = (byte)Math.Round(255 * (1 - ci) * (1 - ki));
                        bgra[i * 4 + 1] = (byte)Math.Round(255 * (1 - mi) * (1 - ki));
                        bgra[i * 4] = (byte)Math.Round(255 * (1 - yi) * (1 - ki));
                        bgra[i * 4 + 3] = Sample(alpha, i, 255);
                    }
                    break;
                }
                default: // RGB
                {
                    var r = plane(0); var g = plane(1); var b = plane(2);
                    for (var i = 0; i < count; i++)
                    {
                        bgra[i * 4 + 2] = Sample(r, i, 0);
                        bgra[i * 4 + 1] = Sample(g, i, 0);
                        bgra[i * 4] = Sample(b, i, 0);
                        bgra[i * 4 + 3] = Sample(alpha, i, 255);
                    }
                    break;
                }
            }
        }

        private byte[] ReadMergedImageData()
        {
            var bgra = new byte[_width * _height * 4];
            if (Remaining < 2)
            {
                for (var i = 3; i < bgra.Length; i += 4) bgra[i] = 255;
                return bgra;
            }
            var compression = U16();
            var planes = new Dictionary<int, byte[]>();

            if (compression == 1)
            {
                // Row-length table covers every channel, then all row data.
                var rowLengths = new int[_channels * _height];
                for (var i = 0; i < rowLengths.Length; i++)
                    rowLengths[i] = _psb ? (int)U32() : U16();
                var bytesPerSample = _depth / 8;
                var rowBytes = _width * bytesPerSample;
                for (var c = 0; c < _channels; c++)
                {
                    var raw = new byte[_width * _height * bytesPerSample];
                    for (var y = 0; y < _height; y++)
                    {
                        var rowData = ReadBytes(rowLengths[c * _height + y]);
                        PackBitsDecode(rowData, raw.AsSpan(y * rowBytes, rowBytes));
                    }
                    planes[ChannelId(c)] = To8Bit(raw);
                }
            }
            else if (compression is 2 or 3)
            {
                var bytesPerSample = _depth / 8;
                var raw = new byte[_channels * _width * _height * bytesPerSample];
                var compressed = ReadBytes(Remaining);
                using var input = new MemoryStream(compressed);
                using var zlib = new ZLibStream(input, CompressionMode.Decompress);
                var read = 0;
                while (read < raw.Length)
                {
                    var n = zlib.Read(raw, read, raw.Length - read);
                    if (n == 0) break;
                    read += n;
                }
                var planeBytes = _width * _height * bytesPerSample;
                for (var c = 0; c < _channels; c++)
                {
                    var planeRaw = raw.AsSpan(c * planeBytes, planeBytes).ToArray();
                    if (compression == 3)
                        ApplyPrediction(planeRaw, _width, _height);
                    planes[ChannelId(c)] = To8Bit(planeRaw);
                }
            }
            else // raw
            {
                for (var c = 0; c < _channels; c++)
                    planes[ChannelId(c)] = DecodePlane(0, _width, _height, Remaining);
            }

            FillPixels(bgra, _width, _height,
                id => planes.TryGetValue(id, out var plane) ? plane : null);
            return bgra;
        }

        /// <summary>Maps a merged-image channel index to a layer channel ID.</summary>
        private int ChannelId(int index)
        {
            var colorChannels = _colorMode switch { 1 or 2 => 1, 4 => 4, _ => 3 };
            return index < colorChannels ? index : -1;
        }

        private byte[] To8Bit(byte[] raw)
        {
            if (_depth == 8) return raw;
            var result = new byte[raw.Length / 2];
            for (var i = 0; i < result.Length; i++)
                result[i] = raw[i * 2];
            return result;
        }
    }
}
