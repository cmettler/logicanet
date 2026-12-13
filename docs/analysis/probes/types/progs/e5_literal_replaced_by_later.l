@Engine("duckdb");
# No variable: a bad literal is replaced by any later bad node, a bad non-literal stays.
T() :- 1 == "a", true == Length(5);
