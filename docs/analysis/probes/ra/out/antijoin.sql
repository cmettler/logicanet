-- The reference's negation, NOT EXISTS and an anti join: same bag, NULL keys and duplicates included?
CREATE TABLE o AS SELECT * FROM (VALUES (1, 'a'), (1, 'a'), (2, 'b'), (NULL, 'c'), (3, NULL), (4, 'd')) t(k, s);
CREATE TABLE i AS SELECT * FROM (VALUES (1, 'x'), (1, 'y'), (NULL, 'z'), (4, NULL)) t(k, w);
CREATE TABLE r1 AS SELECT o.k, o.s FROM o WHERE (SELECT MIN(CASE WHEN v.unnested_pod = 0 THEN 1 ELSE NULL END) FROM i, (select unnest([0]) as unnested_pod) as v WHERE i.k = o.k) IS NULL;
CREATE TABLE r2 AS SELECT o.k, o.s FROM o WHERE NOT EXISTS (SELECT 1 FROM i WHERE i.k = o.k);
CREATE TABLE r3 AS SELECT o.k, o.s FROM o ANTI JOIN i ON i.k = o.k;
SELECT 'reference' AS form, count(*) AS n FROM r1 UNION ALL SELECT 'not exists', count(*) FROM r2 UNION ALL SELECT 'anti join', count(*) FROM r3;
SELECT 'r1 except all r2' AS diff, count(*) FROM (SELECT * FROM r1 EXCEPT ALL SELECT * FROM r2)
UNION ALL SELECT 'r2 except all r1', count(*) FROM (SELECT * FROM r2 EXCEPT ALL SELECT * FROM r1)
UNION ALL SELECT 'r1 except all r3', count(*) FROM (SELECT * FROM r1 EXCEPT ALL SELECT * FROM r3)
UNION ALL SELECT 'r3 except all r1', count(*) FROM (SELECT * FROM r3 EXCEPT ALL SELECT * FROM r1);
-- an aggregation subquery with and without the decoration
SELECT o.k, (SELECT SUM(CASE WHEN v.unnested_pod = 0 THEN i.k ELSE NULL END) FROM i, (select unnest([0]) as unnested_pod) as v WHERE i.k = o.k) AS decorated,
       (SELECT SUM(i.k) FROM i WHERE i.k = o.k) AS plain FROM o ORDER BY 1;
