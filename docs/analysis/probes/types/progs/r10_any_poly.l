@Engine("duckdb");
# Inside the component a column of unknown type is used once as a number and once as a string.
P(x) :- Ext(x);
P(x) :- P(a), P(b), a + 1 == 2, b ++ "s" == "t", Ext(x);
