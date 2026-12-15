# DbspNet recursion probes

Probes of DbspNet's recursion (`D:\repos\dbsp-net` at `600edee`) as an incremental backend for Logicanet.
They back report 13 (`docs/analysis/13-dbspnet.md`). To run them, copy this folder into a scratch directory
beside a clone of DbspNet named `dbsp-net` (the project references `..\dbsp-net\src\…`); do not build inside
`D:\repos\dbsp-net`.

## Layout

- `..\dbsp-net\` — a clone of `D:\repos\dbsp-net` (`git clone D:\repos\dbsp-net dbsp-net`), HEAD `600edee`.
  The probes build against it; nothing is built or run in `D:\repos\dbsp-net` itself.
- `Probes.csproj` — console app, `net10.0;net11.0`, `ProjectReference` to the clone's `DbspNet.Sql` and
  `DbspNet.Core` (which target `net10.0` only).
- `Harness.cs` — `Run` (a compiled program, a multiset mirror of its tables, the step-by-step comparison of
  the integrated output with an oracle), `Mirror`, and a transitive-closure oracle.
- `Program.cs` — the cases. Each compiles a program through the public API (`SqlProgram.Compile`, or
  `PlanToCircuit.CompileProgram` for hand-built plans, or the Core `CircuitBuilder` for `h*`), pushes inserts
  and deletes over several steps (a script, then seeded random toggles), and compares the output after every
  step with an oracle computed in plain C# from the mirrored tables (naive fixpoint, Floyd–Warshall, BFS).

## Run

```
cd <scratchpad>\dbsp\probes
dotnet build -c Release
dotnet bin\Release\net10.0\Probes.dll          # every case
dotnet bin\Release\net10.0\Probes.dll b        # cases whose name starts with "b"
dotnet bin\Release\net11.0\Probes.dll a        # the same on .NET 11
```

Each case prints `[seconds] case | accepted | correct | note`, and a markdown table at the end. `f1b`
(a cycle in a path-enumerating recursion) runs to the 10,000-iteration cap and takes about 14 minutes;
`g2` (a divergent counter) about 3 s; `g3` (chains of up to 10,001 edges) about 80 s.

`results.txt` holds the output of the runs the report quotes (net10.0, net11.0 and NativeAOT).

NativeAOT check: `dotnet publish -c Release -f net10.0 -r win-x64 -p:AotProbe=true -o aot`, then
`aot\Probes.exe a`. `AotProbe` sets `PublishAot` on this project only: a global `-p:PublishAot=true` turns the
AOT analyzers on in the clone's libraries, whose warnings-as-errors then fail the build. From Git Bash the
link step fails (`'vswhere.exe' is not recognized`); run the publish from PowerShell with
`${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer` on `PATH`. `aot-publish.log` has the ILC
warnings (`aot-warnings.txt`, deduplicated).
