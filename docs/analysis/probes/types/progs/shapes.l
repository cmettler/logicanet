@Engine("duckdb");
Q(1, "a"); Q(2, "b");
P(x, s: Sum{y :- Q(y, z)}, m? Max= x, n? += 1) distinct :- Q(x, t), x > 0, ~Q(x, "zz"), t == "a", u = (if x == 1 then t else "q"), u in ["a", t];
