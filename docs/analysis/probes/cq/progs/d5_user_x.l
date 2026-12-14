@Engine("duckdb");
T(1, "a"); T(2, "b");
G(x, y) = x + y;
P6() :- T(x, s), G(1) > 0;
H(x) = x + Zz();
Zz() = y + 1;
P8() :- T(x, s), H(1) > 0;
