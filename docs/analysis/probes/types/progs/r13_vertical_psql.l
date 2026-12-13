@Engine("psql");
@Recursive(A, 3);
A(x) :- B(x);
B(x) :- C(x);
C(x) :- A(x);
C(1);
