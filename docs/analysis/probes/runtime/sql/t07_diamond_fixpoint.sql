create table edge as select * from (values (1,2),(2,3),(3,1),(3,4)) t(a,b); create table chain as select i as a, i+1 as b from range(1, 9) r(i);
with recursive s(it, a, b) as (
  select 0, null::int, null::int
  union all
  select * from (
    with prev as (select a, b from s where a is not null), cnt as (select max(it) as it from s),
         nxt as (select a, b from edge union select p.a, e.b from prev p, edge e where e.a = p.b),
         same as (select (select list(r order by r) from prev r) is not distinct from (select list(r order by r) from nxt r) as c)
    select (select it from cnt) + 1 as it, n.a, n.b from nxt n
    where not (select c from same) and (select it from cnt) < 1000000000) z
) select it, count(*) from s group by it order by it desc limit 3;
