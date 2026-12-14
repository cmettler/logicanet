@Engine("duckdb", type_checking: false);
T(1, "a"); T(2, "b");
One(x) :- T(x, s);
P(z) :- One(zz: z);
P2(z) :- One(x, ..r), z == r.b;
