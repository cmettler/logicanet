create table edge as select i as a, i+1 as b from range(1, 200 + 1) r(i);
.timer on
with recursive s(tag, it, rows) using key (tag) as (
  select 'TC', 0, []::struct(a bigint, b bigint)[]
  union
  select * from (
    with prev as (select unnest(rows, recursive := true) from s),
         nxt as (select a, b from edge union all select p.a, e.b from prev p, edge e where e.a = p.b),
         nl as (select coalesce(list(r order by r), []) as l from nxt r)
    select 'TC', s.it + 1, nl.l from s, nl where nl.l is distinct from list_sort(s.rows)) z
) select it as iterations, len(rows) as final_rows from s;
