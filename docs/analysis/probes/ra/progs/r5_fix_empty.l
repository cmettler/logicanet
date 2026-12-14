# The fixpoint of P is the empty relation: Array{} == Array{} is NULL == NULL, so the stop never fires.
@Engine("duckdb");
@Recursive(P, -1);
Q(1); Q(2);
P(x) :- Q(x), x < 0;
P(x) :- P(x), x < 0;
Test(n? += 1) distinct :- P(x);
