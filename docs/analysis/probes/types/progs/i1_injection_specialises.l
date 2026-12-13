@Engine("duckdb");
# Whole-program pass: Wrap's list is [Singular] and its record {a: Any}: no names. After Wrap is injected into T,
# TypeInferenceForStructure types the same nodes with x = 1 and "s".
Wrap(x) = [x];
Rec(x) = [{a: x}];
T(Wrap(1), Rec("s"));
