@Engine("duckdb");
# A type error that only a fixpoint finds: column 1 is Str after three rounds (the diamond types two and
# leaves it Any), and Q uses it as a number.
P(null, null, null, "s");
P(d, a, b, c) :- P(a, b, c, d);
Q(b + 1) :- P(a, b, c, d);
