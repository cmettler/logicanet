# Vertical with another member: Even cuts the cycle, Odd is injected or a CTE.
@Engine("duckdb");
@Recursive(Even, 4, mode: null);
Even(0);
Odd(x + 1) :- Even(x); Odd(-1);
Even(x + 1) :- Odd(x), x > 0;
Test(e: List{x :- Even(x)}, o: List{x :- Odd(x)});
