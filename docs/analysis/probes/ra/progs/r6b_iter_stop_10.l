# Iterative with a stop; members A < N < S < Z by name. The stop can fire in either half.
@Engine("duckdb");
@Recursive(N, 60, mode: "iterative", stop: S, satellites: [A, Z]);
N() = 0 :- ~N();
N() = N() + 1;
S() :- N() >= 10;
A() = N();
Z() = N();
Test(n: N(), a: A(), z: Z());
