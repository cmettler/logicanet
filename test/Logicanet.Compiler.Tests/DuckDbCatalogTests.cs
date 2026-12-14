using Logicanet.Compiler.Model;

namespace Logicanet.Compiler.Tests;

/// <summary>U2: the catalog of DuckDB's functions, and the list of DuckDB 2.0.1's shipped with the compiler.</summary>
public sealed class DuckDbCatalogTests
{
    /// <summary>The rows of <c>duckdb_functions()</c> a catalog is made from.</summary>
    internal const string Rows =
        "SELECT function_name, function_type, parameters, return_type FROM duckdb_functions() ORDER BY ALL";

    // The shipped list is DuckDB.NET's DuckDB 2.0.1, as a fresh in-memory database has it. With LOGICANET_WRITE_CATALOG
    // set, the test writes the list (src/Logicanet.Compiler/Model/DuckDbFunctions.tsv) instead of comparing.
    [Fact]
    public void TheShippedListIsDuckDbs()
    {
        using var host = new DuckDbHost();
        Assert.Equal("v2.0.1", host.Lines("SELECT version()")[0]);
        DuckDbCatalog fresh = DuckDbCatalog.FromRows(host.FunctionRows(Rows));
        string path = Path.Combine(Corpus.RepositoryRoot, "src", "Logicanet.Compiler", "Model", "DuckDbFunctions.tsv");
        if (Environment.GetEnvironmentVariable("LOGICANET_WRITE_CATALOG") is { Length: > 0 })
        {
            File.WriteAllText(path, fresh.ToText());
            return;
        }

        Assert.Equal(fresh.ToText(), DuckDbCatalog.BuiltIn.ToText());
        Assert.Equal(File.ReadAllText(path).ReplaceLineEndings("\n"), DuckDbCatalog.BuiltIn.ToText());
    }

    [Theory]
    [InlineData("levenshtein", "levenshtein")]
    [InlineData("JaroWinklerSimilarity", "jaro_winkler_similarity")]
    [InlineData("Log10", "log10")]
    [InlineData("ToBase64", "to_base64")]
    [InlineData("JSONExtract", "json_extract")]
    [InlineData("Sha256", "sha256")]
    [InlineData("LEVENSHTEIN", "levenshtein")]
    [InlineData("Jaro_Winkler", null)]
    [InlineData("1abc", null)]
    public void ANameIsDuckDbsOrCamelCase(string name, string? sql)
    {
        Assert.Equal(sql, DuckDbCatalog.SqlName(name));
    }

    // A host's cache asks the database again only for what DuckDB's own functions do not answer.
    [Fact]
    public void ARecordingCatalogKnowsWhatItDependsOn()
    {
        DuckDbCatalog builtIn = DuckDbCatalog.Recording(DuckDbCatalog.BuiltIn);
        Assert.NotNull(builtIn.Function("Levenshtein"));
        Assert.NotNull(builtIn.Table("range"));
        Assert.False(builtIn.DependsOnHost);
        Assert.Null(builtIn.Function("score"));
        Assert.True(builtIn.DependsOnHost);

        DuckDbCatalog withMacro = DuckDbCatalog.FromRows([("score", "macro", ["a", "b"], null), ("levenshtein", "scalar", ["s1", "s2"], "BIGINT")]);
        Assert.False(builtIn.Agrees(withMacro));
        DuckDbCatalog asked = DuckDbCatalog.Recording(withMacro);
        Assert.Equal(DuckDbFunctionKind.Macro, asked.Function("score")!.Kind);
        Assert.True(asked.Agrees(DuckDbCatalog.FromRows([("score", "macro", ["a", "b"], null)])));
        Assert.False(asked.Agrees(DuckDbCatalog.FromRows([("score", "macro", ["a"], null)])));
    }

    [Fact]
    public void TheShippedListHasDuckDbsKinds()
    {
        DuckDbCatalog catalog = DuckDbCatalog.BuiltIn;
        Assert.Equal(DuckDbFunctionKind.Scalar, catalog.Function("levenshtein")!.Kind);
        Assert.Equal("BIGINT", catalog.Function("Levenshtein")!.ReturnType);
        Assert.Equal(DuckDbFunctionKind.Aggregate, catalog.Function("ApproxCountDistinct")!.Kind);
        Assert.Equal(DuckDbFunctionKind.Table, catalog.Table("read_csv")!.Kind);
        Assert.Contains("header", catalog.Table("ReadCsv")!.Parameters);
        Assert.Equal(DuckDbFunctionKind.Table, catalog.Table("range")!.Kind);
        Assert.Equal(DuckDbFunctionKind.Scalar, catalog.Function("range")!.Kind);
        Assert.Null(catalog.Function("row_number"));
        Assert.Null(catalog.Function("no_such_function"));
    }
}
