@Engine("duckdb");
# Three sibling aggregations, each with a local variable x of another type.
# The first two are separate scopes; the third shares the second's.
T(a, b, c) :- a = List{x :- x in [1]}, b = List{x :- x in ["s"]}, c = List{x :- x in [true]};
