# The goal is a member of an iterative component (its final is @Ground by inheritance).
@Engine("duckdb");
@Recursive(Even, 12, mode: "iterative");
Even(0);
Odd(x + 1) :- Even(x);
Even(x + 1) :- Odd(x);
