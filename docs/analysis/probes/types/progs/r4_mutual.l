@Engine("duckdb");
# Mutual recursion: the type of Even's column is only known through Odd and back.
Even(0);
Even(n + 1) :- Odd(n), n < 10;
Odd(n + 1) :- Even(n), n < 10;
