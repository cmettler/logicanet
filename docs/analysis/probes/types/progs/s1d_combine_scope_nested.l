@Engine("duckdb");
# Nested: the inner aggregation sees the outer aggregation's local y.
T(a) :- a = List{y :- y in [1], 2 == Sum{y :- z in [1]}};
U(a) :- a = List{y :- y in [1], "s" == Max{y :- z in [1]}};
