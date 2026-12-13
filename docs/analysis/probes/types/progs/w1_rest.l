@Engine("duckdb");
Q(1, "s", c: true) = 5;
# ..r in a body takes every field of Q, also the ones named beside it, and the value.
A(r) :- Q(x, ..r);
# ..r in a head: the signature has the single field *.
P(..r) :- Q(..r);
# A caller's arguments are looked up in that record.
B(x, y) :- P(x, c: y);
