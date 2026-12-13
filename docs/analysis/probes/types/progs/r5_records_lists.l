@Engine("duckdb");
# Recursion that builds records and lists.
E("a", "b"); E("b", "c");
Path(x, y, {hops: 1, via: [x]}) :- E(x, y);
Path(x, z, {hops: p.hops + 1, via: ArrayConcat(p.via, [y])}) :- Path(x, y, p), E(y, z), p.hops < 5;
