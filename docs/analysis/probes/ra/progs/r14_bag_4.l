# Bag semantics: a non-distinct recursion counts derivations; the count depends on the number of rounds.
@Engine("duckdb");
@Recursive(P, 4);
E(1, 2); E(2, 1);
P(x) :- E(x, y);
P(y) :- P(x), E(x, y);
Test(n? += 1) distinct :- P(x);
