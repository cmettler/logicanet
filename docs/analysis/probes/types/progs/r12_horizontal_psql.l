@Engine("psql");
@Recursive(A, 3);
A(x) :- B(x), A(x);
A(x) :- C(x);
B(x) :- C(x), B(x);
B(x) :- A(x);
C(x) :- A(x);
C(1);
