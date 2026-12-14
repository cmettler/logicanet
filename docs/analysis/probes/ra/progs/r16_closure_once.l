# The iteration closure runs once: a loop reached only through a closure-compiled step of another loop is not closed.
# Loop N: steps N, Stop. Stop reads X of the ring X -> Y -> Z -> X; the goal does not.
@Engine("duckdb");
@Recursive(X, 3);
X(0);
X(v + 1) :- Y(v), v < 20;
Y(v) :- Z(v);
Z(v) :- X(v);
@Recursive(N, 10, stop: Stop);
N() = 0 :- ~N();
N() = N() + 1;
Stop() :- N() >= 3, X(v), v >= 0;
Test(n: N());
Direct(n: N(), m? Max= v) distinct :- X(v);
