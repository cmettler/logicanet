@Engine("duckdb");
@Recursive(A, 0);
# Depth 0: recursion is left in the program. The "complexity" of a predicate on a cycle depends on the order in
# which Python iterates a set of names, so the inference order of B and C, and with it C's type, depends on
# PYTHONHASHSEED.
A(x) :- B(x), C(x);
B(x) :- C(x);
B("s");
C(x) :- B(x), A(x);
