@Engine("duckdb");
# Ext has no rules: its columns are unconstrained at every use, independently.
A(x, y) :- Ext(x, y), x == 1;
B(x, y) :- Ext(x, y), x == "s";
C(a, b) :- A(a), B(b), Ext(a, b);
