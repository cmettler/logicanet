# Stop with a cadence: the stop is looked at only when a member's run count is a multiple of 3.
@Engine("duckdb");
@Recursive(N, 100, stop: Stop, stop_cadence: 3, satellites: [Later]);
N() = 0 :- ~N();
N() = N() + 1;
Stop() :- N() >= 7;
Later() = N();
Test(n: N(), later: Later());
