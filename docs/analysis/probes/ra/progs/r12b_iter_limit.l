# @Limit on a member of an iterative (flat) recursion: the annotation moves to the template and every level
# inherits it, so the state is cut at every level. In the diamond style it applies to the final only.
@Engine("duckdb");
@Recursive(N, 7, mode: "iterative");
@OrderBy(N, "col0 desc"); @Limit(N, 3);
N(0);
N(x + 1) :- N(x), x < 50;
N(100 + x) :- N(x), x == 0;
Test(l? List= x) distinct :- N(x);
