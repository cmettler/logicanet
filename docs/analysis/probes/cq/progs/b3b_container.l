@Engine("duckdb");
T(1, "a"); T(2, "b");
P(x) :- T(x, s), s in Container(["a", "c"]);
