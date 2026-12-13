@Engine("duckdb");
# Two closed records with the same fields and conflicting field types: no error is reported.
P({a: 1});
Q({a: "s"});
R() :- P(r), Q(r);
