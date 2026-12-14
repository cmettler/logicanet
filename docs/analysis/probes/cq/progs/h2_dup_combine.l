@Engine("duckdb");
T(1, "a"); T(2, "b"); T(3, "b");
MySum(x) = Sum(x) + 0;
Dup(n, m) :- n == Sum{y :- T(y, s)}, n > 0, m == n + 1;
UserAgg(s, t? MySum= x) distinct :- T(x, s);
