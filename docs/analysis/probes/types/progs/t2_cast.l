@Engine("duckdb");
T(Cast(x, {a: Num, b: [Str]}), Cast(y, "BIGINT"), TryCast(z, {c: Bool})) :- x == {a: 1, b: ["q"]}, y == 1, z == {c: true};
