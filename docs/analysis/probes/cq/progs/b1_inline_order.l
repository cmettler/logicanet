@Engine("duckdb");
F(x) = x + 1; G(x) = x * 2; T(1);
P(F(a), b: G(F(a))) :- T(a), G(a) == F(G(a)), c == (if F(a) > 1 then G(a) else F(1)), c > 0;
