WITH RECURSIVE st(tag, it, stopped, col0, logica_value) AS (
  SELECT '#', 0, false, NULL::INTEGER, NULL::INTEGER
  UNION ALL
  SELECT * FROM (
    WITH ctl AS (SELECT it, stopped FROM st WHERE tag = '#'),
      N_portal AS (SELECT col0, logica_value FROM st WHERE tag = 'N'),
      PN_portal AS (SELECT logica_value FROM st WHERE tag = 'PN'),
      N_new AS (SELECT col0+1 AS col0, logica_value+1 AS logica_value FROM N_portal WHERE logica_value < 7
                UNION ALL SELECT col0+1, 0 FROM N_portal WHERE logica_value = 0
                UNION ALL SELECT 0, 0),
      Stop_new AS (SELECT 'yes' AS atom WHERE (SELECT MAX(logica_value) FROM N_new) = (SELECT MAX(logica_value) FROM PN_portal)),
      PN_new AS (SELECT logica_value FROM N_new)
    SELECT 'N', c.it + 1, false, n.col0, n.logica_value FROM ctl c, N_new n
    UNION ALL
    SELECT 'PN', c.it + 1, false, NULL, p.logica_value FROM ctl c, PN_new p WHERE NOT c.stopped
    UNION ALL
    SELECT 'PN', c.it + 1, false, NULL, p.logica_value FROM ctl c, PN_portal p WHERE c.stopped
    UNION ALL
    SELECT '#', c.it + 1, EXISTS (SELECT 1 FROM Stop_new), NULL, NULL FROM ctl c
      WHERE NOT c.stopped AND c.it + 1 < 32
  )
),
N_diamond AS (SELECT col0, logica_value FROM st WHERE tag = 'N' AND it = (SELECT max(it) FROM st))
SELECT * FROM (
  SELECT col0+1 AS col0, logica_value+1 AS logica_value FROM N_diamond WHERE logica_value < 7
  UNION ALL SELECT col0+1, 0 FROM N_diamond WHERE logica_value = 0
  UNION ALL SELECT 0, 0) ORDER BY logica_value, col0;
