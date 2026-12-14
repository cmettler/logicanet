using System.Diagnostics;
using System.Text;

using Logicanet.Compiler.Tests;

namespace Logicanet.Fabricator.Tests;

/// <summary>
/// DuckDB 2.0.1 with Fabricator, as its command line: one process per script, an in-memory database, the managed
/// payload of the Fabricator build, and the adapter's own build output as the only plugin directory. Where Fabricator
/// is not built (<c>FABRICATOR_BUILD</c>, default <c>../fabricator-extension/build/release-v2</c> beside this
/// repository) the tests are skipped.
/// </summary>
internal static class Duck
{
    private static readonly Lazy<string?> Build = new(FindBuild);

    public static string Executable => Path.Combine(Build.Value!, "duckdb.exe");

    public static string ManagedDirectory => Path.Combine(Build.Value!, "extension", "fabricator", "fabricator");

    /// <summary>The adapter's build output, of the configuration these tests were built in.</summary>
    public static string PluginDirectory
    {
        get
        {
            string configuration = new DirectoryInfo(Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory)).Parent!.Name;
            return Path.Combine(Corpus.RepositoryRoot, "src", "Logicanet.Fabricator", "bin", configuration, "net10.0");
        }
    }

    /// <summary>Skips the test when there is no Fabricator build to run.</summary>
    public static void Require()
    {
        if (Build.Value is null)
        {
            Assert.Skip("No Fabricator build (set FABRICATOR_BUILD to its build/release-v2 directory).");
        }
    }

    /// <summary>The plugin archive the adapter's build packs for the host's runtime.</summary>
    public static string PluginArchive => Path.Combine(PluginDirectory, "..", "Logicanet.Fabricator.net10.0.plugin.zip");

    /// <summary>Runs <paramref name="sql"/>; its output lines in list mode without a header, and its errors. The plugin
    /// directory is the adapter's build output unless <paramref name="pluginDirectory"/> says otherwise.</summary>
    public static (List<string> Lines, string Errors) Run(string sql, string? workingDirectory = null, string? pluginDirectory = null)
    {
        Require();
        var start = new ProcessStartInfo(Executable, "-no-agent -list -noheader")
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            StandardInputEncoding = new UTF8Encoding(false),
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            WorkingDirectory = workingDirectory ?? Path.GetTempPath(),
        };
        start.Environment["FABRICATOR_MANAGED_DIR"] = ManagedDirectory;
        start.Environment["FABRICATOR_PLUGIN_DIR"] = pluginDirectory ?? PluginDirectory;
        using var process = Process.Start(start)!;
        Task<string> output = process.StandardOutput.ReadToEndAsync();
        Task<string> errors = process.StandardError.ReadToEndAsync();
        process.StandardInput.Write(sql);
        process.StandardInput.Close();
        if (!process.WaitForExit(TimeSpan.FromMinutes(5)))
        {
            process.Kill(entireProcessTree: true);
            throw new TimeoutException("DuckDB did not finish within 5 minutes.");
        }

        return ([.. output.Result.Split('\n').Select(static l => l.TrimEnd('\r')).Where(static l => l.Length > 0)], errors.Result);
    }

    /// <summary>Deletes a temporary directory, waiting a little while a scanner still holds a file just written there;
    /// what cannot be deleted stays for the system's own clean-up of temporary files.</summary>
    public static void TryDelete(string directory)
    {
        for (int attempt = 0; attempt < 20; attempt++)
        {
            try
            {
                Directory.Delete(directory, recursive: true);
                return;
            }
            catch (IOException) when (attempt < 19)
            {
                Thread.Sleep(250);
            }
            catch (IOException)
            {
                return;
            }
            catch (UnauthorizedAccessException)
            {
                Thread.Sleep(250);
            }
        }
    }

    /// <summary>A string literal of DuckDB.</summary>
    public static string Literal(string text) => "'" + text.Replace("'", "''", StringComparison.Ordinal) + "'";

    private static string? FindBuild()
    {
        string directory = Environment.GetEnvironmentVariable("FABRICATOR_BUILD")
            ?? Path.Combine(Corpus.RepositoryRoot, "..", "fabricator-extension", "build", "release-v2");
        return File.Exists(Path.Combine(directory, "duckdb.exe"))
            && File.Exists(Path.Combine(directory, "extension", "fabricator", "fabricator", "Fabricator.Abstractions.dll"))
            ? Path.GetFullPath(directory)
            : null;
    }
}
