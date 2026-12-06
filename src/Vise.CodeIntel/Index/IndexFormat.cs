using Vise.CodeIntel.Engine;

namespace Vise.CodeIntel.Index;

/// <summary>
/// The stored form of a tree index: binary, every string once in a table, then files and their definitions as table
/// references. A file of another format or engine version reads as nothing.
/// </summary>
public static class IndexFormat
{
    private const int FormatVersion = 2;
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
            Definitions: f.Definitions.Select(d => (Kind: Id(d.Kind), Name: Id(d.Name), Qualified: Id(d.Qualified), d.Line, d.EndLine, d.MinArguments, d.MaxArguments)).ToList())).ToList();

        using var writer = new BinaryWriter(stream, System.Text.Encoding.UTF8, leaveOpen: true);
        writer.Write(Magic);
        writer.Write(FormatVersion);
        writer.Write(TreeIndex.EngineVersion);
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
            }
        }
    }

    public static TreeIndex? Read(Stream stream)
    {
        using var reader = new BinaryReader(stream, System.Text.Encoding.UTF8, leaveOpen: true);
        try
        {
            if (!reader.ReadBytes(Magic.Length).AsSpan().SequenceEqual(Magic) || reader.ReadInt32() != FormatVersion || reader.ReadInt32() != TreeIndex.EngineVersion)
            {
                return null;
            }

            var table = new string[reader.ReadInt32()];
            for (var i = 0; i < table.Length; i++)
            {
                table[i] = reader.ReadString();
            }

            var files = new IndexedFile[reader.ReadInt32()];
            for (var f = 0; f < files.Length; f++)
            {
                var path = table[reader.ReadInt32()];
                var hash = table[reader.ReadInt32()];
                var language = table[reader.ReadInt32()];
                var definitions = new Definition[reader.ReadInt32()];
                for (var d = 0; d < definitions.Length; d++)
                {
                    definitions[d] = new Definition(
                        table[reader.ReadInt32()], table[reader.ReadInt32()], table[reader.ReadInt32()], reader.ReadInt32(), reader.ReadInt32(), reader.ReadInt32(), reader.ReadInt32());
                }

                files[f] = new IndexedFile(path, hash, language, definitions);
            }

            return new TreeIndex(files);
        }
        catch (Exception e) when (e is EndOfStreamException or IndexOutOfRangeException)
        {
            return null;
        }
    }
}
