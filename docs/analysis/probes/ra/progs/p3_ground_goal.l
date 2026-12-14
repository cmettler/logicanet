# The goal itself is @Ground; a second goal reads it.
@Engine("duckdb");
Base(1); Base(2);
@Ground(G, copy_to_file: "<scratchpad>/ra/probes/out/tmp/p3_copy.csv"); G(x) :- Base(x);
@Ground(H); H(x) :- G(x), x > 1;
Other(x) :- H(x);
