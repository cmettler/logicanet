@Engine("duckdb");
# Which missing field the message names depends on PYTHONHASHSEED: S's open record {b, c} is built by iterating a set.
P({a: 1});
S(r) :- x == r.bb, y == r.cc, z == r.dd;
T() :- P(r), S(r);
