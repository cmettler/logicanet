@Engine("duckdb");
@Recursive(A, 10, mode: "iterative");
# B has only a recursive rule, so B_ifr0 is proven empty and A_ifr1 reads nil instead of B_ifr0.
A(x) :- B(x);
B(x + 1) :- C(x);
C(x) :- A(x);
C(1);
