WITH RECURSIVE st(tag, it, stopped, n_rows, pn_rows) USING KEY (tag) AS (
  SELECT '#', 0, false, NULL::STRUCT(col0 INTEGER, logica_value INTEGER)[], NULL::STRUCT(logica_value INTEGER)[]
  UNION
  SELECT * FROM (
    WITH ctl AS (SELECT it, stopped FROM st WHERE tag = '#'),
      N_portal AS (SELECT unnest(n_rows, recursive := true) FROM recurring.st WHERE tag = 'N'),
      PN_portal AS (SELECT unnest(pn_rows, recursive := true) FROM recurring.st WHERE tag = 'PN'),
      N_new AS (SELECT col0+1 AS col0, logica_value+1 AS logica_value FROM N_portal WHERE logica_value < 7
                UNION ALL SELECT col0+1, 0 FROM N_portal WHERE logica_value = 0
                UNION ALL SELECT 0, 0),
      Stop_new AS (SELECT 'yes' AS atom WHERE (SELECT MAX(logica_value) FROM N_new) = (SELECT MAX(logica_value) FROM PN_portal)),
      PN_new AS (SELECT logica_value FROM N_new)
    SELECT 'N', c.it + 1, false, (SELECT list(n) FROM N_new n), NULL FROM ctl c
    UNION ALL
    SELECT 'PN', c.it + 1, false, NULL, (SELECT list(p) FROM PN_new p) FROM ctl c WHERE NOT c.stopped
    UNION ALL
    SELECT '#', c.it + 1, EXISTS (SELECT 1 FROM Stop_new), NULL, NULL FROM ctl c
      WHERE NOT c.stopped AND c.it + 1 < 32
  )
),
N_diamond AS (SELECT unnest(n_rows, recursive := true) FROM st WHERE tag = 'N')
SELECT * FROM (
  SELECT col0+1 AS col0, logica_value+1 AS logica_value FROM N_diamond WHERE logica_value < 7
  UNION ALL SELECT col0+1, 0 FROM N_diamond WHERE logica_value = 0
  UNION ALL SELECT 0, 0) ORDER BY logica_value, col0;
