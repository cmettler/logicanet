# mode: null, two cycles that do not share the representative: horizontal (levels of every member, Jacobi).
@Engine("duckdb");
@Recursive(A, 6, mode: null);
A() = 0 :- ~A();
A() = B() + 1;
B() = A() + 1;
B() = C() + 100 :- C() < 0;
C() = B() + 1;
Test(a: List{x :- x = A()}, b: List{x :- x = B()}, c: List{x :- x = C()});
