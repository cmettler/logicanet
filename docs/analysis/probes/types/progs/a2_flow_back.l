@Engine("duckdb");
# Types flow back into an earlier rule of the same predicate through the shared signature cells.
T(x, [x]) :- Ext(x);
T(1, l) :- l == [];
