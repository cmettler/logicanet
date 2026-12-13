create table edge as select i as a, i+1 as b from range(1, 200 + 1) r(i);
.timer on
with recursive tc(a,b) as (select a,b from edge union select tc.a, e.b from tc, edge e where e.a = tc.b) select count(*) as final_rows from tc;
