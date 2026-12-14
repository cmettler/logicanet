"""Shows the RuleStructures the reference builds when it compiles one predicate.

  python -X utf8 -B cq.py <file.l> --pred P [--stages extract,inject,eliminate,typed] [--sql] [--full-sql]
                                           [--native] [--run] [--rules]
  python -X utf8 -B cq.py --text "T(x) :- x in [1,2];" --pred T

--native keeps the program's @Engine (default: every @Engine becomes "duckdb").
--rules lists the rules of the program (after unfolding, functors, library) whose head matches a regex.
--run executes the plan with the reference's runner (Concertina on an in-memory DuckDB) and prints rows.
"""

import argparse
import os
import re
import sys

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, HERE)
import cqlib  # noqa: E402


def main():
  ap = argparse.ArgumentParser()
  ap.add_argument('file', nargs='?')
  ap.add_argument('--text')
  ap.add_argument('--pred', default='Test')
  ap.add_argument('--stages', default='extract,inject,eliminate')
  ap.add_argument('--sql', action='store_true')
  ap.add_argument('--full-sql', action='store_true')
  ap.add_argument('--native', action='store_true')
  ap.add_argument('--rules')
  ap.add_argument('--types', action='store_true')
  ap.add_argument('--brief', action='store_true', help='one line per compiled rule: head <- tables')
  ap.add_argument('--no-tables', action='store_true', help='show only the root rules and their combines')
  args = ap.parse_args()
  if args.file:
    with open(args.file, encoding='utf-8') as f:
      text = f.read()
    root = os.path.dirname(os.path.abspath(args.file))
    if os.path.abspath(args.file).replace('\\', '/').lower().startswith(cqlib.LOGICA.lower()):
      os.chdir(cqlib.LOGICA)
  else:
    text = args.text
  program, cap, sql, error = cqlib.Compile(text, args.pred, force_duckdb=not args.native, types=args.types)
  if args.rules and program:
    for name, rule in program.rules:
      if re.search(args.rules, name):
        print('RULE', cqlib.RuleText(rule))
    print()
  if args.brief:
    def Brief(nodes, indent=''):
      for n in nodes:
        st = n['stages'].get('eliminate') or n['stages'].get('inject') or n['stages'].get('extract') or {'tables': []}
        ex = n['stages'].get('extract', {'tables': []})
        print('%s%s%s [%s]  reads: %s   (before injection: %s)' % (
            indent, 'combine in ' if n['is_combine'] else '', n['head'], n['outcome'],
            ', '.join(p for _, p in st['tables']) or '-', ', '.join(p for _, p in ex['tables']) or '-'))
        Brief(n['children'], indent + '  ')
    Brief(cap.roots)
    if error:
      print('ERROR', error)
    return
  cqlib.PrintTree(cap.roots, stages=tuple(args.stages.split(',')), sql=args.sql, tables=not args.no_tables)
  if error:
    print('ERROR', error)
  if args.full_sql and sql:
    print('---- formatted sql')
    print(sql)


if __name__ == '__main__':
  main()
