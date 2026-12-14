# @OrderBy and @Limit on the goal, on a CTE, with "DESC" as its own element; union with limit.
@Engine("duckdb");
Base(1); Base(2); Base(3); Base(4);
@OrderBy(Top, "col0 desc"); @Limit(Top, 2);
Top(x) :- Base(x); Top(x + 10) :- Base(x);
@OrderBy(Test, "col0"); @Limit(Test, 3);
Test(x) :- Top(x); Test(x) :- Base(x), x < 3;
