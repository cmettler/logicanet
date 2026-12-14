@Engine("duckdb");
S(a: 1, b: 2, c: 3); S(a: 4, b: 5, c: 6);
UseRest(b) :- S(a:, ..r), b == r.b;
