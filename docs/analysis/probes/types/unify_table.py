"""The unification table of reference_algebra.Unify, by running it: for each pair of types, what the two
cells hold afterwards and whether they are linked (same root cell)."""
import sys
sys.dont_write_bytecode = True
import dump_types as D
from type_inference.research import reference_algebra as ra
R = ra.TypeReference

def Make(kind):
  return {
      'Any': lambda: R('Any'), 'Singular': lambda: R('Singular'), 'Sequential': lambda: R('Sequential'),
      'Num': lambda: R('Num'), 'Str': lambda: R('Str'), 'Bool': lambda: R('Bool'), 'Time': lambda: R('Time'),
      '[Any]': lambda: R([R('Any')]), '[Num]': lambda: R([R('Num')]), '[Str]': lambda: R([R('Str')]),
      '{a:Num,..}': lambda: R(ra.OpenRecord({'a': R('Num')})),
      '{b:Str,..}': lambda: R(ra.OpenRecord({'b': R('Str')})),
      '{a:Num}': lambda: R(ra.ClosedRecord({'a': R('Num')})),
      '{a:Num,b:Str}': lambda: R(ra.ClosedRecord({'a': R('Num'), 'b': R('Str')})),
  }[kind]()

def Root(t):
  while isinstance(t.target, R):
    t = t.target
  return t

kinds = ['Any', 'Singular', 'Sequential', 'Num', 'Str', 'Bool', 'Time', '[Any]', '[Num]', '[Str]',
         '{a:Num,..}', '{b:Str,..}', '{a:Num}', '{a:Num,b:Str}']
print('%-14s %-14s  %-34s %-34s %s' % ('a', 'b', 'a after', 'b after', 'linked'))
for i, ka in enumerate(kinds):
  for kb in kinds[i:]:
    for x, y in ([(ka, kb)] if ka == kb else [(ka, kb), (kb, ka)]):
      a, b = Make(x), Make(y)
      ra.Unify(a, b)
      ta, tb = D.TypeText(a), D.TypeText(b)
      if x != ka and (ta, tb) == previous[::-1] and (Root(a) is Root(b)) == previous_linked:
        continue  # symmetric: print once
      previous, previous_linked = (ta, tb), Root(a) is Root(b)
      print('%-14s %-14s  %-34s %-34s %s' % (x, y, ta, tb, 'linked' if Root(a) is Root(b) else ''))

print()
print('-- direction when both are Any: Unify(a, b) makes a point to b')
a, b = R('Any'), R('Any'); ra.Unify(a, b); print('   a.target is b:', a.target is b, ' b.target:', b.target)
print('-- a cell that is already bad absorbs nothing and spreads nothing')
a, b = R('Num'), R('Str'); ra.Unify(a, b); c = R('Any'); ra.Unify(c, a); print('   c after Unify(c, bad):', D.TypeText(c))
print('-- lists: only the first list\'s element is looked at for a new error')
bad1, bad2 = R('Num'), R('Str'); ra.Unify(bad1, bad2)
l1, l2 = R([bad1]), R([R('Num')]); ra.Unify(l1, l2); print('   Unify([bad], [Num]):', D.TypeText(l1), '|', D.TypeText(l2))
l1, l2 = R([R('Num')]), R([bad1]); ra.Unify(l1, l2); print('   Unify([Num], [bad]):', D.TypeText(l1), '|', D.TypeText(l2))
print('-- records with a conflicting field: the record is not bad, its field is')
a, b = R(ra.ClosedRecord({'a': R('Num')})), R(ra.ClosedRecord({'a': R('Str')})); ra.Unify(a, b)
print('   ', D.TypeText(a), '| IsBadType:', a.IsBadType(), '| rendered:', ra.RenderType(ra.VeryConcreteType(a)))
print('-- closed records with different fields: the second cell\'s error nests the first')
a, b = R(ra.ClosedRecord({'a': R('Num')})), R(ra.ClosedRecord({'b': R('Str')})); ra.Unify(a, b)
print('   a:', str(ra.VeryConcreteType(a))); print('   b:', str(ra.VeryConcreteType(b)))
print('-- a record that contains itself')
x = R('Any'); r = R(ra.ClosedRecord({'a': x})); ra.Unify(x, r)
print('   ', ra.RenderType(ra.VeryConcreteType(r)))
print('-- messages')
for x, y in [('Num', 'Str'), ('Singular', '[Num]'), ('{a:Num}', '{b:Str,..}'), ('Sequential', 'Num'), ('[Num]', '{a:Num}')]:
  a, b = Make(x), Make(y); ra.Unify(a, b)
  print('   %s with %s:  a %s' % (x, y, D.Clean(str(ra.VeryConcreteType(a)))))
  print('   %s            b %s' % (' ' * (len(x) + len(y) + 6), D.Clean(str(ra.VeryConcreteType(b)))))
