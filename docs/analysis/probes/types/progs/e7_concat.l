@Engine("duckdb");
A(x) :- x == "a" ++ "b";
B(x) :- x == [1] ++ [2];
C(x, y, z) :- z == x ++ y;
C2(x, y, z) :- z == x ++ y, y in [x];
