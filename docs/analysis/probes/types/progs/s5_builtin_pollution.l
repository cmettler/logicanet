@Engine("duckdb");
# A user predicate named like a built-in is unified with the built-in's shared cells.
# Greatest's cell x is the same cell as =='s, so afterwards == compares only numbers.
Greatest(a, b) = a + b;
T() :- U("a" == "b");
U(x) :- x == true;
