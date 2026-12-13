@Engine("duckdb");
# P's second rule has a conflict that needs the recursive call's type (y is Num, Length wants Str): it shows
# only in the final copy of the rule, which comes after every rule of the program. Z's error is reported.
P(1);
P(x) :- P(y), x == 2, Length(y) > 0;
Z(x) :- x == 1 + "z";
