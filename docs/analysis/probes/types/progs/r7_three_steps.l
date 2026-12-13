@Engine("duckdb");
# A rotation of three columns: the string needs two rounds to reach every column, the diamond gives it two.
P(null, null, "s");
P(c, a, b) :- P(a, b, c);
