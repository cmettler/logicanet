@Engine("duckdb");
N() = 0;
N() = N() + 1 :- N() < 10;
