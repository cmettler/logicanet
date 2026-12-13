create table edge as select i as a, i+1 as b from range(1, 200 + 1) r(i);
.timer on
with recursive s(it, a, b) as (
  select 0, null::bigint, null::bigint
  union all
  select * from (
    with prev as (select a, b from s where a is not null), cnt as (select max(it) as it from s),
         nxt as (select a, b from edge union all select p.a, e.b from prev p, edge e where e.a = p.b),
         same as (select (select list(r order by r) from prev r) is not distinct from (select list(r order by r) from nxt r) as c)
    select (select it from cnt) + 1 as it, n.a, n.b from nxt n
    where not (select c from same)) z
) select max(it) as iterations, count(*) as rows_accumulated, count(*) filter (where it = (select max(it) from s)) as final_rows from s;
