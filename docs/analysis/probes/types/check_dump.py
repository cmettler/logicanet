"""Checks the prototype oracle (dump_types_corpus.py): does by_origin account for every machinery rule, and how
large is the dump?

  python -X utf8 -B check_dump.py out/dump_duckdb
"""
import collections, glob, json, os, re, sys
base = sys.argv[1]
tally = collections.Counter()
size = 0
unmapped = collections.Counter()
phases = collections.Counter()
for path in glob.glob(os.path.join(base, '**', '*.l.json'), recursive=True):
  size += os.path.getsize(path)
  r = json.load(open(path, encoding='utf-8'))
  tally[r['outcome']] += 1
  if r['outcome'] != 'typed':
    continue
  tally['library ' + ('standard' if r['library'] == 'standard' else 'own')] += 1
  tally['rules'] += len(r['rules'])
  if 'by_origin' not in r:
    continue
  tally['recursive programs'] += 1
  mapped = sum(len(rs) for ph in r['by_origin'].values() for rs in ph.values())
  tally['rules under by_origin'] += mapped
  for ph in r['by_origin'].values():
    for name, rs in ph.items():
      phases[re.sub(r'\d+', 'N', name)] += len(rs)
  machinery = [h for h, _ in r['rules']
               if re.search(r'_ROne|_RZero|_portal|_diamond|_ifr\d+|_fr\d+|_r\d+$|_recursive_head|_MultBodyAggAux', h)]
  members = set(m for d in r['recursion'] for m in d['members'])
  finals = [h for h, _ in r['rules'] if h in members]
  tally['machinery rules by name'] += len(machinery)
  tally['member rules'] += len([h for h in finals if '_MultBodyAggAux' not in h])
  if len(set(machinery) | set(finals)) and mapped < len(set(machinery + finals)):
    unmapped[os.path.relpath(path, base)] += 1
for k, v in sorted(tally.items()):
  print('%8d  %s' % (v, k))
print('phases:', dict(phases))
print('programs where by_origin holds fewer rules than there are machinery heads: %d' % len(unmapped))
print('size of the dump: %.1f MiB' % (size / 1048576))
