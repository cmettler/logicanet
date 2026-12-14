# Fixpoint with a non-distinct rule over a cycle: the bag grows every round, never equal.
@Engine("duckdb");
@Recursive(P, -1);
E(1, 2); E(2, 1);
P(x) :- E(x, y);
P(y) :- P(x), E(x, y);
Test(n? += 1) distinct :- P(x);
