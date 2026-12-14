using System.Text.Json;

namespace Logicanet.Syntax.Tests;

/// <summary>
/// The copy of the reference's programs in <c>corpus/logica</c> (<c>tools/reference/copy_corpus.py</c>): every program
/// of the parse manifest is in it, and where the reference checkout the manifest names is present, every copied file
/// equals its original once CRLF is read as LF (how both parsers read it).
/// </summary>
public sealed class CorpusCopyTests
{
    [Fact]
    public void EveryProgramOfTheManifestIsCopied()
    {
        ReferenceCorpus? corpus = ReferenceCorpus.Load("parse");
        Assert.True(corpus is not null, ReferenceCorpus.Instructions("parse"));
        Assert.True(Directory.Exists(ReferenceCorpus.CopyRoot), "corpus/logica is missing: tools/reference/copy_corpus.py writes it.");
        var missing = corpus.Outcomes.Keys.Where(static p => !File.Exists(Path.Combine(ReferenceCorpus.CopyRoot, p))).ToList();
        Assert.True(missing.Count == 0, "Not in corpus/logica: " + string.Join(", ", missing));
    }

    [Fact]
    public void TheCopyEqualsTheReference()
    {
        string manifest = Path.Combine(ReferenceCorpus.RepositoryRoot, "artifacts", "reference", "parse", "manifest.json");
        Assert.True(File.Exists(manifest), ReferenceCorpus.Instructions("parse"));
        using JsonDocument document = JsonDocument.Parse(File.ReadAllBytes(manifest));
        string checkout = document.RootElement.GetProperty("reference").GetString()!;
        if (!Directory.Exists(checkout))
        {
            Assert.Skip($"The reference checkout {checkout} is not here to compare with.");
        }

        var differ = new List<string>();
        foreach (string file in Directory.EnumerateFiles(ReferenceCorpus.CopyRoot, "*", SearchOption.AllDirectories))
        {
            string relative = Path.GetRelativePath(ReferenceCorpus.CopyRoot, file);
            if (relative == "README.md")
            {
                continue;
            }

            string original = Path.Combine(checkout, relative);
            if (!File.Exists(original) || !Normalised(File.ReadAllBytes(original)).AsSpan().SequenceEqual(Normalised(File.ReadAllBytes(file))))
            {
                differ.Add(relative);
            }
        }

        Assert.True(differ.Count == 0, "Differ from the reference: " + string.Join(", ", differ.Take(20)));
    }

    // CRLF as LF, for text; binary files as they are.
    private static byte[] Normalised(byte[] data)
    {
        if (Array.IndexOf(data, (byte)0) >= 0)
        {
            return data;
        }

        var result = new List<byte>(data.Length);
        for (int i = 0; i < data.Length; i++)
        {
            if (data[i] == '\r' && i + 1 < data.Length && data[i + 1] == '\n')
            {
                continue;
            }

            result.Add(data[i]);
        }

        return [.. result];
    }
}
