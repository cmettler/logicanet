@Engine("duckdb");
# P's column is the closed record {a: Num, b: Str}; Q passes a literal that lacks b.
P({a: 1, b: "x"});
Q() :- P({a: 2});
