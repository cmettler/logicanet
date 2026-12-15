"""T3: compares two runs of the reference dumps, file by file, as JSON.

    python -X utf8 -B compare.py <run A> <run B> [dir ...]

A run is a directory holding parse/, quirks/, model/, types/, cq/, ra/, functions/, results/, results-own/ (the
oracle in artifacts/reference/ is one; run_seed.sh writes others). Left out of the comparison: "seconds" (timing), the
run's own directory inside messages, the stop files and working directory of the results dump (tmp/, cwd/), the
oracle's extra runs ("model", "cli", "inline", "plan"), and in results the row order of a goal that is not ordered
("rows" compared as a sorted multiset; "text", "second" and "rows2" dropped: "second" and "rows2" are the dump's own
second run, "text" prints the rows in their order). A goal whose rows differ and that either run's second run calls
unstable ("lists", "differs", "order!") is listed apart, not counted. T3_CORPUS_ONLY=1 leaves out golden/ and the
manifest's golden entries (the oracle's results-own was dumped without them).
"""
import json
import os
import re
import sys

DIRS = ['parse', 'quirks', 'model', 'types', 'cq', 'ra', 'functions', 'results', 'results-own']


def files(root):
  out = {}
  for d, subdirs, fs in os.walk(root):
    subdirs[:] = [s for s in subdirs if s not in ('tmp', 'cwd')
                  and not (os.environ.get('T3_CORPUS_ONLY') and s == 'golden')]
    for f in fs:
      if f.endswith('.json'):
        p = os.path.join(d, f)
        out[os.path.relpath(p, root).replace('\\', '/')] = p
  return out


def normalise(o, roots, results):
  if isinstance(o, dict):
    # Left out also: the extra runs of the oracle's results dump (--model, --cli, --inline, --plans).
    o = {k: normalise(v, roots, results) for k, v in o.items()
         if k != 'seconds' and not (results and k in ('model', 'cli', 'inline', 'plan'))}
    if results and isinstance(o.get('entries'), list) and os.environ.get('T3_CORPUS_ONLY'):
      o['entries'] = [e for e in o['entries'] if e.get('kind') == 'corpus']
    if results and 'outcome' in o and ('goal' in o or 'name' in o):
      o.pop('second', None)
      o.pop('rows2', None)
      if not o.get('ordered', True):
        o.pop('text', None)
        if isinstance(o.get('rows'), list):
          o['rows'] = sorted(o['rows'], key=lambda r: json.dumps(r, sort_keys=True))
    return o
  if isinstance(o, list):
    return [normalise(v, roots, results) for v in o]
  if isinstance(o, str):
    for r in roots:
      for form in {r, r.replace('\\', '/'), r.replace('/', '\\')}:
        o = o.replace(form, '<RUN>')
    o = re.sub(r'logical_stop_[0-9_.]+', 'logical_stop_<T>', o)
    return o
  return o


def first_difference(a, b, path=''):
  if type(a) is not type(b):
    return path, a, b
  if isinstance(a, dict):
    for k in sorted(set(a) | set(b)):
      if k not in a or k not in b:
        return f'{path}/{k}', a.get(k, '<missing>'), b.get(k, '<missing>')
      d = first_difference(a[k], b[k], f'{path}/{k}')
      if d:
        return d
    return None
  if isinstance(a, list):
    if len(a) != len(b):
      return f'{path}[len]', len(a), len(b)
    for i, (x, y) in enumerate(zip(a, b)):
      d = first_difference(x, y, f'{path}[{i}]')
      if d:
        return d
    return None
  return None if a == b else (path, a, b)


def main():
  a_root, b_root = os.path.abspath(sys.argv[1]), os.path.abspath(sys.argv[2])
  dirs = sys.argv[3:] or DIRS
  total = 0
  for d in dirs:
    fa, fb = files(os.path.join(a_root, d)), files(os.path.join(b_root, d))
    same, diffs, nondet = 0, [], []
    for k in sorted(set(fa) | set(fb)):
      if k not in fa or k not in fb:
        diffs.append((k, 'only in ' + ('A' if k in fa else 'B'), None, None))
        continue
      roots = [os.path.join(a_root, d), os.path.join(b_root, d), a_root, b_root]
      results = d.startswith('results')
      with open(fa[k], encoding='utf-8') as f:
        ja = normalise(json.load(f), roots, results)
      with open(fb[k], encoding='utf-8') as f:
        jb = normalise(json.load(f), roots, results)
      diff = first_difference(ja, jb)
      while diff and results:
        m = re.match(r'/goals\[(\d+)\]', diff[0])
        if not m:
          break
        with open(fa[k], encoding='utf-8') as f:
          ra = json.load(f)
        with open(fb[k], encoding='utf-8') as f:
          rb = json.load(f)
        i = int(m.group(1))
        unstable = {g.get('second') for g in (ra['goals'][i], rb['goals'][i])} & {'differs', 'lists', 'order!'}
        if not unstable:
          break
        nondet.append((k, ra['goals'][i]['goal'], sorted(unstable)))
        # the rest of the file must still agree
        ja['goals'][i] = jb['goals'][i] = None
        diff = first_difference(ja, jb)
      if diff:
        diffs.append((k,) + diff)
      else:
        same += 1
    total += len(diffs)
    print(f'{d}: {same} same, {len(diffs)} differ, {len(nondet)} goals differ that their own second run calls unstable')
    for k, g, u in nondet:
      print(f'  unstable {k} {g} {u}')
    for k, p, x, y in diffs:
      show = lambda v: (json.dumps(v, ensure_ascii=False)[:160] if v is not None else '')
      print(f'  {k} {p}\n    A: {show(x)}\n    B: {show(y)}')
  print('differences:', total)


if __name__ == '__main__':
  main()
