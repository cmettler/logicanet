-- A CTE read twice: one evaluation or two?
WITH r AS (SELECT x, random() AS v FROM range(3) t(x))
SELECT a.x, a.v = b.v AS same FROM r a, r b WHERE a.x = b.x ORDER BY 1;
-- NOT MATERIALIZED
WITH r AS NOT MATERIALIZED (SELECT x, random() AS v FROM range(3) t(x))
SELECT a.x, a.v = b.v AS same FROM r a, r b WHERE a.x = b.x ORDER BY 1;
-- An inline subquery written twice
SELECT a.x, a.v = b.v AS same FROM (SELECT x, random() AS v FROM range(3) t(x)) a, (SELECT x, random() AS v FROM range(3) t(x)) b WHERE a.x = b.x ORDER BY 1;
-- A CTE read once inside another CTE read twice, with nextval
CREATE SEQUENCE IF NOT EXISTS s1;
WITH r AS (SELECT x, nextval('s1') AS v FROM range(3) t(x))
SELECT a.x, a.v, b.v FROM r a, r b WHERE a.x = b.x ORDER BY 1;
