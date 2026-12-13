CREATE TABLE edges AS SELECT range AS src, range + 1 AS dst FROM range(50);
CREATE TABLE audit(i INTEGER);
.timer on
SELECT count(*) AS closure_rows, max(dst - src) AS longest FROM fluid_replacement_query('
{% exec %}CREATE TEMP TABLE tc AS SELECT src, dst FROM edges{% endexec %}
{% exec %}CREATE TEMP TABLE delta AS SELECT * FROM tc{% endexec %}
{% for i in (1..200) %}
{% exec %}CREATE OR REPLACE TEMP TABLE nxt AS SELECT DISTINCT d.src, e.dst FROM delta d JOIN edges e ON d.dst = e.src EXCEPT SELECT * FROM tc{% endexec %}
{% query c %}SELECT count(*) AS k FROM nxt{% endquery %}
{% if c[0].k == 0 %}{% break %}{% endif %}
{% exec %}INSERT INTO tc SELECT * FROM nxt{% endexec %}
{% exec %}CREATE OR REPLACE TEMP TABLE delta AS SELECT * FROM nxt{% endexec %}
{% endfor %}
SELECT * FROM {{ publish(''tc'') }}');
-- same loop, but the generated SQL names the temp table directly (no publish)
SELECT count(*) FROM fluid_replacement_query('{% exec %}CREATE TEMP TABLE tc2 AS SELECT src, dst FROM edges{% endexec %}SELECT * FROM tc2');
-- the native single-statement alternative
SELECT count(*) AS closure_rows FROM (WITH RECURSIVE tc(src, dst) AS (SELECT src, dst FROM edges UNION SELECT tc.src, e.dst FROM tc JOIN edges e ON tc.dst = e.src) SELECT * FROM tc);
-- bind runs on EXPLAIN: count side effects of a bind-time write
EXPLAIN SELECT * FROM fluid_replacement_query('{% exec %}INSERT INTO audit VALUES (1){% endexec %}SELECT 1 AS x');
SELECT count(*) AS audit_rows_after_explain FROM audit;
