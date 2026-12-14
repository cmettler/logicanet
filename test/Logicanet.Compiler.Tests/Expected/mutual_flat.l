@Engine("duckdb");
@Recursive(Even, 3, mode: null);
Even(0);
Odd(x + 1) :- Even(x), x < 6;
Even(x + 1) :- Odd(x), x < 6;
