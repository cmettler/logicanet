@Engine("duckdb");
# The type of column 1 reaches column 0 only after two applications of the rule:
# round 1 gives (Any, Str) from the fact and the swap gives (Str, Any); round 2 joins them.
P(null, "s");
P(y, x) :- P(x, y);
Q(a) :- P(a, b);
