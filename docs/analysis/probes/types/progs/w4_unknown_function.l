@Engine("duckdb");
# Functions that types_of_builtins does not list constrain nothing.
T(x, y, z) :- x == Lower("A"), y == Upper(1) + 1, z == Sqrt("four");
