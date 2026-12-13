@Engine("duckdb", threads: 4);
@DefineFlag("limit_a", "10");
@DefineFlag("tbl", "my_table");
@AttachDatabase("mydb", "my.duckdb");
@Dataset("mydb");
Raw(a:, b:) :- `${tbl}`(a:, b:);
Raw2(a:) :- `(select 1 as a)`(a:);
Raw3(a:) :- main.some_table(a:);

@Ground(Stored);
Stored(a:, b2: b * 2) :- Raw(a:, b:), a < ToInt64(FlagValue("limit_a"));

@NoInject(Helper);
Helper(a:) :- Stored(a:);
Inlined(a:, c: a + 1) :- Helper(a:);
@NoWith(Sub);
Sub(a:) distinct :- Inlined(a:);

F(x) = x * 2 + 1;
G(x) = F(F(x));
Use(a:, g: G(a), c:) :- Sub(a:), Inlined(a:, c:), Raw2(a:), Raw3(a:);

Twice(x) --> x * 2;
UseUdf(y: Twice(a)) :- Sub(a:);

Base(1); Base(2);
Other(10); Other(20);
Doubled(x * 2) :- Base(x);
DoubledOther := Doubled(Base: Other);
UseMake(x) :- DoubledOther(x);
