@Engine("duckdb");
# A rotation of four columns: three rounds are needed, the diamond types two.
P(null, null, null, "s");
P(d, a, b, c) :- P(a, b, c, d);
L([a]) :- P(a, b, c, d);
