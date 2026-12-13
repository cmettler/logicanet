@Engine("duckdb");
# Two bad nodes: the literal "a" + 1 comes first in the walk, the variable y later. The variable wins.
T(x, y) :- x == "a" + 1, y == 1, y == "s";
