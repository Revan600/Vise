using Vise.CodeIntel.Engine;

namespace Vise.CodeIntel.Index;

/// <summary>
/// The stored form of a tree index: binary, every string once in a table, then files and their definitions as table
/// references, under a SHA-256 of them. A file of another format or engine version, cut short or damaged, reads as nothing.
/// </summary>
public static class IndexFormat
{
    private const int FormatVersion = 5;
    private const int HashBytes = 32;
    private static readonly byte[] Magic = "VIDX"u8.ToArray();

    public static void Write(Stream stream, TreeIndex index)
    {
        var strings = new Dictionary<string, int>(StringComparer.Ordinal);
        var table = new List<string>();
        int Id(string text)
        {
            if (!strings.TryGetValue(text, out var id))
            {
                strings[text] = id = table.Count;
                table.Add(text);
            }

            return id;
        }

        var files = index.Files.Select(f => (Path: Id(f.Path), Hash: Id(f.Hash), Language: Id(f.LanguageHash),
            Definitions: f.Definitions.Select(d => (Kind: Id(d.Kind), Name: Id(d.Name), Qualified: Id(d.Qualified), d.Line, d.EndLine, d.MinArguments, d.MaxArguments,
                Signature: Id(d.Signature), Summary: Id(d.Summary), d.DocLine)).ToList())).ToList();

        using var payload = new MemoryStream();
        using var writer = new BinaryWriter(payload, System.Text.Encoding.UTF8, leaveOpen: true);
        writer.Write(table.Count);
        foreach (var text in table)
        {
            writer.Write(text);
        }

        writer.Write(files.Count);
        foreach (var file in files)
        {
            writer.Write(file.Path);
            writer.Write(file.Hash);
            writer.Write(file.Language);
            writer.Write(file.Definitions.Count);
            foreach (var d in file.Definitions)
            {
                writer.Write(d.Kind);
                writer.Write(d.Name);
                writer.Write(d.Qualified);
                writer.Write(d.Line);
                writer.Write(d.EndLine);
                writer.Write(d.MinArguments);
                writer.Write(d.MaxArguments);
                writer.Write(d.Signature);
                writer.Write(d.Summary);
                writer.Write(d.DocLine);
            }
        }

        writer.Flush();
        using var header = new BinaryWriter(stream, System.Text.Encoding.UTF8, leaveOpen: true);
        header.Write(Magic);
        header.Write(FormatVersion);
        header.Write(TreeIndex.EngineVersion);
        header.Write(System.Security.Cryptography.SHA256.HashData(payload.GetBuffer().AsSpan(0, (int)payload.Length)));
        header.Write(payload.Length);
        header.Write(payload.GetBuffer(), 0, (int)payload.Length);
    }

    public static TreeIndex? Read(Stream stream)
    {
        using var header = new BinaryReader(stream, System.Text.Encoding.UTF8, leaveOpen: true);
        try
        {
            if (!header.ReadBytes(Magic.Length).AsSpan().SequenceEqual(Magic) || header.ReadInt32() != FormatVersion || header.ReadInt32() != TreeIndex.EngineVersion)
            {
                return null;
            }

            var sum = header.ReadBytes(HashBytes);
            var length = header.ReadInt64();
            if (length < 0 || length > int.MaxValue || (stream.CanSeek && length > stream.Length - stream.Position))
            {
                return null;
            }

            var bytes = header.ReadBytes((int)length);
            if (bytes.Length != length || !System.Security.Cryptography.SHA256.HashData(bytes).AsSpan().SequenceEqual(sum))
            {
                return null;
            }

            using var reader = new BinaryReader(new MemoryStream(bytes, writable: false), System.Text.Encoding.UTF8);
            var table = new string[Count(reader, bytes.Length)];
            for (var i = 0; i < table.Length; i++)
            {
                table[i] = reader.ReadString();
            }

            var files = new IndexedFile[Count(reader, bytes.Length)];
            for (var f = 0; f < files.Length; f++)
            {
                var path = table[reader.ReadInt32()];
                var hash = table[reader.ReadInt32()];
                var language = table[reader.ReadInt32()];
                var definitions = new Definition[Count(reader, bytes.Length)];
                for (var d = 0; d < definitions.Length; d++)
                {
                    definitions[d] = new Definition(
                        table[reader.ReadInt32()], table[reader.ReadInt32()], table[reader.ReadInt32()], reader.ReadInt32(), reader.ReadInt32(), reader.ReadInt32(), reader.ReadInt32(),
                        table[reader.ReadInt32()], table[reader.ReadInt32()], reader.ReadInt32());
                }

                files[f] = new IndexedFile(path, hash, language, definitions);
            }

            return new TreeIndex(files);
        }
        catch (Exception e) when (e is EndOfStreamException or IndexOutOfRangeException or InvalidDataException or FormatException or OverflowException)
        {
            return null;
        }
    }

    // A count no longer than the bytes that could hold it: a damaged one never asks for gigabytes.
    private static int Count(BinaryReader reader, int bytes) =>
        reader.ReadInt32() is var count && count >= 0 && count <= bytes ? count : throw new InvalidDataException("bad count");
}
