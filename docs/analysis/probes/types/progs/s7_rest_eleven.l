@Engine("duckdb");
# ..r of a predicate with eleven positional columns: Revive turns only the keys "0".."9" back into numbers.
P(0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10);
P(0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 11);
Q(r.c) :- r == {c: s}, P(..s);
