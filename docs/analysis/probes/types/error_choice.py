"""Which bad node does TypeErrorChecker report? Runs ContextualizedError.ReplaceIfMoreUseful on every sequence
of up to three bad nodes of the kinds: V variable, L literal, E other expression, U node without
expression_heritage (a combine), UV variable without heritage. Prints which position wins."""
import itertools, sys
sys.dont_write_bytecode = True
import dump_types as D
from type_inference.research import infer

def Node(kind, i):
  context = 'UNKNOWN LOCATION' if kind.startswith('U') else 'ctx%d' % i
  variable = 'v%d' % i if kind.endswith('V') else None
  expression = {'literal': {}} if kind == 'L' else ({'variable': {}} if kind.endswith('V') else {'call': {}})
  return ('error%d' % i, context, variable, expression)

kinds = ['V', 'L', 'E', 'U', 'UV']
rows = {}
for n in (1, 2, 3):
  for seq in itertools.product(kinds, repeat=n):
    e = infer.ContextualizedError()
    for i, k in enumerate(seq):
      e.ReplaceIfMoreUseful(*Node(k, i))
    rows[seq] = int(e.type_error[-1])
for seq, winner in rows.items():
  if len(seq) == 2:
    print('%-8s -> %s' % (' '.join(seq), ['first', 'second'][winner]))
# The rule that explains all of them:
def Predict(seq):
  current = 0
  for i in range(1, len(seq)):
    c, new = seq[current], seq[i]
    if c.startswith('U') or (not c.endswith('V') and new.endswith('V')) or c == 'L':
      current = i
  return current
assert all(Predict(seq) == w for seq, w in rows.items()), 'rule does not explain the table'
print('rule holds for all %d sequences: replace the current choice when it has no location, or when it is not'
      ' a variable and the new one is, or when it is a literal' % len(rows))
