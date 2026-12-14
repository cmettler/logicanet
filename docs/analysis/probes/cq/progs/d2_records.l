@Engine("duckdb");
T(1, "a"); T(2, "b");
R(r) :- T(a, b), r == {a:, b: {c: b, d: a + 1}};
R({a: 7, b: {c: "z", d: 8}});
P1(x, y) :- R(r), r == {a: x, b: {c: y, d: z}};
P2(x, y) :- R(r), {a: x, b: {c: y, d: z}} == r;
P4(x, y) :- R(r), {a: x, b: q} == r, q == {c: y, d: z};
P5(x, y) :- R({a: x, b: {c: y, d: 2}});
