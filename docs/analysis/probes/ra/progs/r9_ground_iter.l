# A user's @Ground on a member, iterative and diamond.
@Engine("duckdb");
@Recursive(N, 8, mode: "iterative");
@Ground(N, "logica_home.my_n");
N(0);
N(x + 1) :- N(x), x < 100;
Test(m? Max= x) distinct :- N(x);
