@Engine("duckdb");
D("a", 1, true); D("b", 2, false);
S(k) += v :- D(k, v);
A(mn? Min= v, mx? Max= k, c? Count= k, av? Avg= v, l? List= k, st? Set= v, am? ArgMin= k -> v, ax? ArgMax= b -> v,
  ar? Array= v -> k, any? AnyValue= b, cat? ++= [k], o? StringAgg= k) distinct :- D(k, v, b);
Top2(x) = ArgMaxK(x, 2);
K() Top2= k -> v :- D(k, v, b);
K2(top? ArgMaxK= k -> v) distinct :- D(k, v, b);
B(x) :- x == Sum{v :- D(k, v)} + Size(List{k :- D(k)});
F(k) = v :- D(k, v);
G(F("a"), {r: F("b")}.r, [F("a")]);
