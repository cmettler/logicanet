@Engine("duckdb");
# P's column is Any: each call site gets its own copy, so one use as a number and one as a string do not clash.
P(x) :- Ext(x);
Q() :- P(a), P(b), a + 1 == 2, b ++ "s" == "t";
# Two columns that share one cell stay tied at the call site.
Same(x, x) :- Ext(x);
R(a, b) :- Same(a, b), a == 1;
