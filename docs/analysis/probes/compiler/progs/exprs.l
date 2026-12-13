@Engine("duckdb");
T(a: 1, b: "x", l: [1, 2, 3], r: {p: 1, q: "s"});
T(a: 2, b: "y", l: [4, 5], r: {p: 2, q: "t"});

E1(s: b ++ "!", cat: l ++ [9], el: l[0], el2: l[a], fld: r.p, arrow: a -> b,
   cond: (if a == 1 then "one" else if a == 2 then "two" else "many"),
   div: a / 2, pw: a ^ 2, md: a % 2, neg: -a, nt: !(a > 1),
   str: ToString(a), i64: ToInt64(a), f64: ToFloat64(b),
   isin: a in [1, 2], isn: a is null, isnn: b is not null,
   an: a > 0 && a < 5 || b == "y", sz: Size(l), cl: Coalesce(b, "z"),
   sq: SqlExpr("lower({x})", {x: b}), rec: {a:, bb: b}) :- T(a:, b:, l:, r:);

E2(a, x) :- T(a:, l:), x in l, x > 1;
E3(..r) :- T(..r);
E4(a, ..rest) :- T(a:, ..rest);
E5(a) :- T(a:), (a == 1 | a == 2);
E6(a) :- T(a:), a == 1 => a == 2;
E7(a, s? += x, c? Count= x, lst? List= x, mx? Max= x, am? ArgMax= x -> x * 2, arr? Array= x -> x) distinct :- T(a:, l:), x in l;
E8(a) = Sum{x :- x in l} :- T(a:, l:);
E9(a) :- T(a:), ~T(a: a + 1);
E10(a, total) :- T(a:), total += (x :- T(a: x), x <= a);
@OrderBy(E11, "a desc", "b");
@Limit(E11, 1);
E11(a:, b:) :- T(a:, b:);
E12(a) distinct :- T(a:);
E13(x) :- x in Range(3), Constraint(x > 0);
