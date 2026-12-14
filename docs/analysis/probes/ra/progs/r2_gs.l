# Gauss-Seidel within a round: order A, B, C (main first, then by share of reads already computed).
# Each member is the previous one plus one; with Jacobi a value would need 3 rounds to go round, here 1.
@Engine("duckdb");
@Recursive(A, 5);
A() = 0 :- ~C();
A() = C() + 1;
B() = A() + 1;
C() = B() + 1;
Test(a: A(), b: B(), c: C());
