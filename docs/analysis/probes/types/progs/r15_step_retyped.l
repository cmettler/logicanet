@Engine("duckdb");
# a is known only through the recursive call. In the whole-program pass the copy P_diamond reads P_portal while
# its columns are still Any, so [a] is [Singular] there. When P_diamond's rule is compiled, the per-rule pass
# reads P_portal's signature again, now resolved by TypeRepr to P's: [a] becomes [Num] and gets its cast.
P(1);
P(b) :- P(a), Size([a]) > 0, b == 2;
