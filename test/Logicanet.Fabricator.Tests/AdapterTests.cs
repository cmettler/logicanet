namespace Logicanet.Fabricator.Tests;

/// <summary>The adapter's functions on small programs, in DuckDB 2.0.1 with Fabricator (decision of 2026-12-14).</summary>
public sealed class AdapterTests
{
    private const string Recursion = "@Recursive(N, 5); N(0); N(x + 1) :- N(x), x < 3; Test(x) :- N(x);";

    // A plan that is one SELECT replaces the call: DuckDB optimises it with the statement around it.
    [Fact]
    public void OneSelectIsTheCall()
    {
        var (lines, errors) = Duck.Run(
            "SELECT col0 FROM logica('T(1); T(2); Test(x + 1) :- T(x);', 'Test') ORDER BY 1;\n"
            + "EXPLAIN SELECT * FROM logica('T(1); T(2); Test(x + 1) :- T(x);', 'Test');\n");
        Assert.Equal("", errors);
        Assert.Equal(["2", "3"], lines.Take(2));
        Assert.DoesNotContain(lines, static l => l.Contains("logica", StringComparison.Ordinal));
    }

    // A loop runs at execution by default, at bind on request; the rows are the same.
    [Theory]
    [InlineData("")]
    [InlineData(", run := 'execute'")]
    [InlineData(", run := 'bind'")]
    [InlineData(", run := 'statement'")]
    public void ALoopRunsEitherWay(string run)
    {
        var (lines, errors) = Duck.Run($"SELECT col0 FROM logica({Duck.Literal(Recursion)}, 'Test'{run}) ORDER BY 1;\n");
        Assert.Equal("", errors);
        Assert.Equal(["0", "1", "2", "3"], lines);
    }

    // At execution nothing runs for an EXPLAIN: the plan shows the call of logica_execute.
    [Fact]
    public void ExplainDoesNotRunTheLoop()
    {
        var (lines, errors) = Duck.Run($"EXPLAIN SELECT * FROM logica({Duck.Literal(Recursion)}, 'Test', run := 'execute');\n");
        Assert.Equal("", errors);
        Assert.Contains(lines, static l => l.Contains("LOGICA_EXECUTE", StringComparison.Ordinal));
    }

    // As one statement (F2, the default) the loop is a recursive CTE in the calling statement's plan: nothing of Logica
    // runs.
    [Theory]
    [InlineData("")]
    [InlineData(", run := 'statement'")]
    public void OneStatementIsARecursiveCte(string run)
    {
        var (lines, errors) = Duck.Run($"EXPLAIN SELECT * FROM logica({Duck.Literal(Recursion)}, 'Test'{run});\n");
        Assert.Equal("", errors);
        Assert.Contains(lines, static l => l.Contains("Rec CTE", StringComparison.Ordinal));
        Assert.DoesNotContain(lines, static l => l.Contains("LOGICA_EXECUTE", StringComparison.Ordinal));
    }

    // A plan that needs setup (here a macro) cannot be one statement: by default it runs at execution; asked for one
    // statement, the call says why not.
    [Fact]
    public void WithoutOneStatementTheDefaultRunsAtExecution()
    {
        const string Program = "F(x) --> 2 * x; Test(F(x)) :- x in [1, 2];";
        var (lines, errors) = Duck.Run(
            $"SELECT col0 FROM logica({Duck.Literal(Program)}, 'Test') ORDER BY 1;\n"
            + $"EXPLAIN SELECT * FROM logica({Duck.Literal(Program)}, 'Test');\n"
            + $"SELECT * FROM logica({Duck.Literal(Program)}, 'Test', run := 'statement');\n");
        Assert.Equal(["2.0", "4.0"], lines.Take(2));
        Assert.Contains(lines, static l => l.Contains("LOGICA_EXECUTE", StringComparison.Ordinal));
        Assert.Contains("cannot be one statement", errors, StringComparison.Ordinal);
    }

    // The least fixpoint (F1, mode: "fixpoint") is DuckDB's native recursion inside the calling statement.
    [Fact]
    public void TheLeastFixpointIsNative()
    {
        const string Program = "Edge(x, x + 1) :- x in Range(100); @Recursive(Reach, mode: \"fixpoint\"); "
            + "Reach(x, y) distinct :- Edge(x, y); Reach(x, z) distinct :- Reach(x, y), Edge(y, z);";
        var (lines, errors) = Duck.Run(
            $"SELECT count(*) FROM logica({Duck.Literal(Program)}, 'Reach');\n"
            + $"EXPLAIN SELECT * FROM logica({Duck.Literal(Program)}, 'Reach');\n");
        Assert.Equal("", errors);
        Assert.Equal("5050", lines[0]);
        Assert.Contains(lines, static l => l.Contains("Rec CTE", StringComparison.Ordinal));
        Assert.DoesNotContain(lines, static l => l.Contains("LOGICA_EXECUTE", StringComparison.Ordinal));
    }

    // Reading leaves nothing behind: a @Ground table is temporary (the user's idea U1).
    [Fact]
    public void ReadingLeavesNothing()
    {
        var (lines, errors) = Duck.Run(
            "SELECT count(*) FROM logica('@Ground(G); G(x) :- x in [1, 2]; Test(x) :- G(x);', 'Test');\n"
            + "SELECT count(*) FROM duckdb_tables();\n"
            + "SELECT count(*) FROM duckdb_schemas() WHERE schema_name = 'logica_home';\n");
        Assert.Equal("", errors);
        Assert.Equal(["2", "0", "0"], lines);
    }

    // CALL logica_run materialises: the @Ground table stays and is reported, the loop state goes.
    [Fact]
    public void RunKeepsTheStoredTables()
    {
        const string Program = "@Ground(G); G(x) :- x in [1, 2, 3]; @Recursive(N, 5); N(0); N(x + 1) :- N(x), x < 3; Test(x, y) :- G(x), N(y);";
        var (lines, errors) = Duck.Run(
            $"CALL logica_run({Duck.Literal(Program)}, 'Test');\n"
            + "SELECT count(*) FROM logica_home.G;\n"
            + "SELECT string_agg(table_name, ',' ORDER BY table_name) FROM duckdb_tables();\n");
        Assert.Equal("", errors);
        Assert.Equal(["G|logica_home.G|3", "Test|NULL|12", "3", "G"], lines);
    }

    // Flags, as a STRUCT or a MAP; a flag the program does not declare is an error.
    [Fact]
    public void FlagsArrive()
    {
        const string Program = "@DefineFlag(\"n\", \"1\"); Test(FlagValue(\"n\"));";
        var (lines, errors) = Duck.Run(
            $"SELECT * FROM logica({Duck.Literal(Program)}, 'Test');\n"
            + $"SELECT * FROM logica({Duck.Literal(Program)}, 'Test', flags := {{n: 'seven'}});\n"
            + $"SELECT * FROM logica({Duck.Literal(Program)}, 'Test', flags := MAP {{'n': 'eight'}});\n"
            + $"SELECT * FROM logica({Duck.Literal(Program)}, 'Test', flags := {{m: 'x'}});\n");
        Assert.Equal(["1", "seven", "eight"], lines.Take(3));
        Assert.Contains("Undefined flags used: ['m']", errors, StringComparison.Ordinal);
    }

    // A file, its imports read relative to it.
    [Fact]
    public void AFileImportsBesideIt()
    {
        string directory = Directory.CreateTempSubdirectory("logicanet-").FullName;
        try
        {
            Directory.CreateDirectory(Path.Combine(directory, "lib"));
            File.WriteAllText(Path.Combine(directory, "lib", "base.l"), "Base(1);\nBase(2);\n");
            File.WriteAllText(Path.Combine(directory, "main.l"), "import lib.base.Base;\nTest(x * 10) :- Base(x);\n");
            var (lines, errors) = Duck.Run(
                $"SELECT col0 FROM logica_file({Duck.Literal(Path.Combine(directory, "main.l"))}, 'Test') ORDER BY 1;\n");
            Assert.Equal("", errors);
            Assert.Equal(["10", "20"], lines);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    // U2: DuckDB's functions and the database's macros, asked of duckdb_functions() at bind; a macro created after a
    // call is seen by the next one (the program is compiled again for the new functions).
    [Fact]
    public void TheDatabasesFunctionsAreCalled()
    {
        const string Scalars = "Test(score(2, b: 3)); Test(Score(4)); Test(levenshtein(\"kitten\", \"sitting\"));";
        const string Table = "Test(i, s) :- squares(4, i:, sq: s), i > 1;";
        var (lines, errors) = Duck.Run(
            $"SELECT * FROM logica({Duck.Literal(Scalars)}, 'Test');\n"
            + "CREATE MACRO score(a, b := 1) AS a * 10 + b;\n"
            + "CREATE MACRO squares(n) AS TABLE SELECT i, i * i AS sq FROM range(n) AS r(i);\n"
            + $"SELECT col0 FROM logica({Duck.Literal(Scalars)}, 'Test') ORDER BY 1;\n"
            + $"SELECT * FROM logica({Duck.Literal(Table)}, 'Test') ORDER BY 1;\n");
        Assert.Contains("Function score is neither one of Logica's nor one of DuckDB's", errors, StringComparison.Ordinal);

        // The first call's error is printed to the output as well, as a warning, before the rows.
        Assert.Equal(["3", "23", "41", "2|4", "3|9"], lines.TakeLast(5));
    }

    // A database's macro may replace a built-in function (DuckDB prefers it): the adapter takes it as the macro, named
    // arguments included, and a program compiled before the macro existed is compiled again.
    [Fact]
    public void AMacroReplacesABuiltIn()
    {
        const string Program = "Test(levenshtein(\"ab\", \"ac\"));";
        var (lines, errors) = Duck.Run(
            $"SELECT * FROM logica({Duck.Literal(Program)}, 'Test');\n"
            + "CREATE MACRO levenshtein(a, b, c := 40) AS c + 2;\n"
            + $"SELECT * FROM logica({Duck.Literal(Program)}, 'Test');\n"
            + $"SELECT * FROM logica({Duck.Literal("Test(levenshtein(\"ab\", \"ac\", c: 0));")}, 'Test');\n");
        Assert.Equal("", errors);
        Assert.Equal(["1", "42", "2"], lines);
    }

    // A temporary macro lives in the caller's connection alone: the adapter's own connections, which ask for the
    // functions, do not see it (a limit, docs/duckdb-functions.md).
    [Fact]
    public void ATemporaryMacroIsNotSeen()
    {
        var (_, errors) = Duck.Run(
            "CREATE TEMP MACRO twice(a) AS 2 * a;\n"
            + "SELECT * FROM logica('Test(twice(4));', 'Test');\n");
        Assert.Contains("Function twice is neither one of Logica's nor one of DuckDB's", errors, StringComparison.Ordinal);
    }

    // A view over a call keeps working: every use binds the call again.
    [Fact]
    public void AViewOverACall()
    {
        var (lines, errors) = Duck.Run(
            $"CREATE VIEW v AS SELECT * FROM logica({Duck.Literal(Recursion)}, 'Test');\n"
            + "SELECT count(*) FROM v;\n"
            + "SELECT count(*) FROM v AS a, v AS b;\n");
        Assert.Equal("", errors);
        Assert.Equal(["4", "16"], lines);
    }

    // The archive installs as a folder plugin (decision of 2026-12-13): fabricator_install_plugin() into an empty
    // root, then the functions are there from the next start.
    [Fact]
    public void TheArchiveInstalls()
    {
        string root = Directory.CreateTempSubdirectory("logicanet-plugins-").FullName;
        try
        {
            var (installed, installErrors) = Duck.Run(
                "SET fabricator_allow_plugin_install = true;\n"
                + $"SELECT name, version, files, activated, coalesce(detail, '') FROM fabricator_install_plugin({Duck.Literal(Path.GetFullPath(Duck.PluginArchive))}, root := {Duck.Literal(root)});\n",
                pluginDirectory: root);
            Assert.Equal("", installErrors);
            if (installed is [var row] && row.Contains("0x800700E1", StringComparison.Ordinal))
            {
                // Windows refused to load an assembly the install wrote: the machine's antivirus policy on new,
                // unsigned files (seen on 2026-12-14). Not this plugin's doing, and not to be worked around.
                Assert.Skip("The antivirus refused to load the installed assemblies (0x800700E1).");
            }

            // Four assemblies (the adapter, the compiler, the parser, the extensions' functions); the detail is
            // Fabricator's note that the plugin's global functions appear at the next start.
            Assert.Single(installed);
            Assert.StartsWith("logica|0.1.0|4|true|", installed[0], StringComparison.Ordinal);
            var (lines, errors) = Duck.Run("SELECT * FROM logica('Test(41 + 1);', 'Test');\n", pluginDirectory: root);
            Assert.Equal("", errors);
            Assert.Equal(["42"], lines);
        }
        finally
        {
            Duck.TryDelete(root);
        }
    }

    // Errors name what is wrong, without the reference's terminal colours.
    [Theory]
    [InlineData("Test(x) :- Missing(x", "Could not parse proposition.")]
    [InlineData("@Engine(\"bigquery\"); Test(1);", "written for @Engine(\"bigquery\")")]
    [InlineData("Test(x) :- T(x);", "Table with name T does not exist")]
    public void ErrorsSayWhy(string program, string message)
    {
        var (_, errors) = Duck.Run($"SELECT * FROM logica({Duck.Literal(program)}, 'Test');\n");
        Assert.Contains(message, errors, StringComparison.Ordinal);
        Assert.DoesNotContain("\u001b[", errors, StringComparison.Ordinal);
    }

    // parser := 'grammar' (U3) reads what the reference rejects only because it splits text, in every run mode: the
    // generated call to logica_execute carries it.
    [Theory]
    [InlineData("")]
    [InlineData(", run := 'execute'")]
    [InlineData(", run := 'bind'")]
    [InlineData(", run := 'statement'")]
    public void TheGrammarParserIsAChoice(string run)
    {
        const string Program = "@Recursive(N, 5); N(0); N(x + 1) :- N(x), x < 3; Test(x * -2) :- N(x);";
        var (lines, errors) = Duck.Run(
            $"SELECT col0 FROM logica({Duck.Literal(Program)}, 'Test', parser := 'grammar'{run}) ORDER BY 1;\n"
            + $"SELECT col0 FROM logica({Duck.Literal(Program)}, 'Test'{run});\n");
        Assert.Equal(["-6", "-4", "-2", "0"], lines.Take(4));
        Assert.Contains("Could not parse expression of a value", errors, StringComparison.Ordinal);
    }

    [Fact]
    public void TheGrammarParsersErrorsHaveLineAndColumn()
    {
        var (_, errors) = Duck.Run(
            $"SELECT * FROM logica({Duck.Literal("Test(1);\nTest(x) :- x in [1, ];")}, 'Test', parser := 'grammar');\n"
            + "SELECT * FROM logica('Test(1);', 'Test', parser := 'pratt');\n");
        Assert.Contains("Line 2, column", errors, StringComparison.Ordinal);
        Assert.Contains("parser := 'pratt' is not one of 'faithful', 'grammar'", errors, StringComparison.Ordinal);
    }

    [Fact]
    public void RunTakesTheGrammarParser()
    {
        const string Program = "T(2, 3); Test(x * -y) :- T(x, y);";
        var (lines, errors) = Duck.Run($"CALL logica_run({Duck.Literal(Program)}, 'Test', parser := 'grammar');\n");
        Assert.Equal("", errors);
        Assert.Equal(["Test|NULL|1"], lines);
    }
}
