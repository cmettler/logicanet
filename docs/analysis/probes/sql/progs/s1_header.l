# Column names of a result.
Named(x, y: 2, zed: "z") :- x == 1;
Nullary() :- 1 == 1;
Fun(x) = x + 1 :- x in [1, 2];
Agg(k: x, n? += 1) distinct :- x in [1, 1, 2];
Keyword(order: 1, select: 2, group: 3, Table: 4);
Upper(MyCol: 1, a_b: 2);
Whole(..r) :- Named(..r);
