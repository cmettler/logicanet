@Engine("duckdb");
T(1, "a"); T(2, "b");
P(x, y) :- T(x, s), y == 1 + 1, 1 + 1 == 2, 3 == 3, x in [1, 2], s in Container("a", "b"),
  !IsNull(x), x is not null, Like(s, "a%"), Constraint(x > 0), x != 7, (x > 0 && x < 9) || x == 4, s ~ Str,
  {a: w} == {a: 5}, w > 1;
