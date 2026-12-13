@Engine("duckdb");
# The same, but T does not depend on anything that is typed after Greatest: T is typed first (complexity 1).
Greatest(a, b) = a + b;
T() :- "a" == "b";
