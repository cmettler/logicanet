# Fixpoint detection compares the main predicate only. M is unchanged for rounds while C (a satellite) still
# counts; when C reaches 5, M would get a second row. The true fixpoint is M = {1, 2}, C = 10.
@Engine("duckdb");
@Recursive(M, -1, satellites: [C]);
C() = 0 :- ~C();
C() = C() + 1 :- C() < 10;
C() = 10 :- C() >= 10;
M(1) distinct;
M(x) distinct :- M(x);
M(2) distinct :- C() >= 5;
Test(m: List{x :- M(x)}, c: C());
