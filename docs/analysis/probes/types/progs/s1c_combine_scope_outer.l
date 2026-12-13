@Engine("duckdb");
# x is seen outside first: all occurrences share one type.
T(x, a) :- x == 1, a = List{x :- x in ["s"]};
