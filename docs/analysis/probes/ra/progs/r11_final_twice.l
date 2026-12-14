# The final of a diamond member is an ordinary predicate: computed again in every statement that reads it.
@Engine("duckdb");
@Recursive(N, 3);
N(0, r) :- r == Rand();
N(x + 1, r) :- N(x, r0), x < 100, r == Rand();
@Ground(G1); G1(x, r) :- N(x, r);
@Ground(G2); G2(x, r) :- N(x, r);
Test(x, same_final: (r1 == r2)) :- G1(x, r1), G2(x, r2);
