@Engine("duckdb");
# The portal seed shows how each type is written as a literal.
P(1, "s", true, t, [1], {a: 1, b: ["x"]}, e, l, [x]) :- t ~ Time, t == CurrentTimestamp(), Ext(e), l == [], Ext(x);
P(a, b, c, d, e, f, g, h, i) :- P(a, b, c, d, e, f, g, h, i);
