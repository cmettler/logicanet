# Iterative (flat) style without a stop: Even/Odd, depth 12.
@Engine("duckdb");
@Recursive(Even, 12, mode: "iterative", ignition: 6);
Even(0);
Odd(x + 1) :- Even(x);
Even(x + 1) :- Odd(x);
Test(e: List{x :- Even(x)}, o: List{x :- Odd(x)});
