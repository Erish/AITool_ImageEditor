using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace AITool.ImageEditor.Core;

/// <summary>
/// The .aiep project format: a zip holding manifest.json plus one raw BGRA
/// entry per layer (zip compression keeps it reasonably small and lossless).
/// </summary>
public static class ProjectFile
{
    public const string Extension = ".aiep";

    private sealed class Manifest
    {
        public int Version { get; set; } = 1;
        public int Width { get; set; }
        public int Height { get; set; }
        public int ActiveIndex { get; set; }
        public List<LayerEntry> Layers { get; set; } = new();
    }

    private sealed class LayerEntry
    {
        public string Name { get; set; } = "";
        public bool Visible { get; set; } = true;
        public double Opacity { get; set; } = 1;
        public string Blend { get; set; } = nameof(BlendMode.Normal);
        public int Width { get; set; }
        public int Height { get; set; }
        public int OffsetX { get; set; }
        public int OffsetY { get; set; }
        public string File { get; set; } = "";
    }

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public static void Save(Document doc, Stream stream)
    {
        using var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true);
        var manifest = new Manifest
        {
            Width = doc.Width,
            Height = doc.Height,
            ActiveIndex = doc.ActiveIndex,
        };

        for (var i = 0; i < doc.Layers.Count; i++)
        {
            var layer = doc.Layers[i];
            var file = $"layers/{i}.bgra";
            manifest.Layers.Add(new LayerEntry
            {
                Name = layer.Name,
                Visible = layer.Visible,
                Opacity = layer.Opacity,
                Blend = layer.Blend.ToString(),
                Width = layer.Width,
                Height = layer.Height,
                OffsetX = layer.OffsetX,
                OffsetY = layer.OffsetY,
                File = file,
            });
            var entry = zip.CreateEntry(file, CompressionLevel.Optimal);
            using var entryStream = entry.Open();
            entryStream.Write(layer.Pixels, 0, layer.Pixels.Length);
        }

        var manifestEntry = zip.CreateEntry("manifest.json", CompressionLevel.Optimal);
        using var manifestStream = manifestEntry.Open();
        JsonSerializer.Serialize(manifestStream, manifest, JsonOptions);
    }

    public static Document Load(Stream stream)
    {
        using var zip = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: true);
        var manifestEntry = zip.GetEntry("manifest.json")
            ?? throw new InvalidDataException("manifest.json が見つかりません。プロジェクトファイルではない可能性があります。");
        Manifest manifest;
        using (var manifestStream = manifestEntry.Open())
        {
            manifest = JsonSerializer.Deserialize<Manifest>(manifestStream, JsonOptions)
                ?? throw new InvalidDataException("manifest.json を読み取れませんでした。");
        }
        if (manifest.Width < 1 || manifest.Height < 1 || manifest.Layers.Count == 0)
            throw new InvalidDataException("プロジェクトの内容が不正です。");

        var doc = new Document(manifest.Width, manifest.Height);
        foreach (var entry in manifest.Layers)
        {
            var zipEntry = zip.GetEntry(entry.File)
                ?? throw new InvalidDataException($"レイヤーデータ {entry.File} が見つかりません。");
            var expected = entry.Width * entry.Height * 4;
            var pixels = new byte[expected];
            using (var entryStream = zipEntry.Open())
            {
                var read = 0;
                while (read < expected)
                {
                    var n = entryStream.Read(pixels, read, expected - read);
                    if (n == 0) throw new InvalidDataException($"レイヤーデータ {entry.File} が途中で終わっています。");
                    read += n;
                }
            }
            doc.Layers.Add(new Layer(entry.Name, entry.Width, entry.Height)
            {
                Visible = entry.Visible,
                Opacity = Math.Clamp(entry.Opacity, 0, 1),
                Blend = Enum.TryParse<BlendMode>(entry.Blend, out var blend) ? blend : BlendMode.Normal,
                OffsetX = entry.OffsetX,
                OffsetY = entry.OffsetY,
                Pixels = pixels,
            });
        }
        doc.ActiveIndex = Math.Clamp(manifest.ActiveIndex, 0, doc.Layers.Count - 1);
        return doc;
    }
}
