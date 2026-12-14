# Members before and after the stop predicate in a round. Order: N (main), Stop, then A (reads N), Z (reads A).
@Engine("duckdb");
@Recursive(N, 100, stop: Stop, satellites: [A, Z]);
N() = 0 :- ~N();
N() = N() + 1;
Stop() :- N() >= 5;
A() = N();
Z() = A();
Test(n: N(), a: A(), z: Z());
