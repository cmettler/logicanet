# Flags: textual substitution in the finished SQL, in every statement and in table names.
@Engine("duckdb");
@DefineFlag("name", "a");
@DefineFlag("tbl", "logica_home.flagged_${name}");
@DefineFlag("ext", "logica_home.flagged_a");
Base(1, "a"); Base(2, "b"); Base(3, "${name}");
@Ground(G, "${tbl}"); G(x, s) :- Base(x, s);
Test(x, f, y) :- G(x, s), s == "${name}", f == FlagValue("name"), `${ext}`(y), y == x;
