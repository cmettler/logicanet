@Engine("duckdb");
# An element of a list is Singular; Singular with Sequential gives Str.
C3(x, y) :- y == x ++ x, x in [1, 2];
