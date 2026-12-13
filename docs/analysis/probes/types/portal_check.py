"""Checks the last step of the diamond schedule: after TypeRepr, P_portal's signature is a copy of P's.
Compares the PHASES schedule's portal signatures with the reference's, on the given programs."""
import copy, os, sys
sys.dont_write_bytecode = True
import dump_types as D
import corpus_types as C
import recursion_experiment as R
from parser_py import parse
from compiler import universe

files = [os.path.abspath(f) for f in sys.argv[1:]]
os.chdir(D.LOGICA)
same = different = 0
for path in files:
  parse.TOO_MUCH = 'too much'
  rules = C.ForceDuckDb(parse.ParseFile(open(path, encoding='utf-8').read())['rule'])
  try:
    program = universe.LogicaProgram(copy.deepcopy(rules))
    whole, decisions = R.WholeProgram(rules)
    typer = R.Phases(whole, decisions)
  except Exception as e:  # pylint: disable=broad-except
    print('%s: skipped (%s)' % (os.path.basename(path), type(e).__name__))
    continue
  for name, signature in typer.signatures.items():
    if name.endswith('_portal') and name in program.predicate_signatures:
      a = R.SignatureText(program.predicate_signatures[name])
      b = R.SignatureText(signature)
      final = R.SignatureText(program.predicate_signatures[name[:-len('_portal')]])
      if a == b:
        same += 1
      else:
        different += 1
        print('%s %s: ref %s | phases %s' % (os.path.basename(path), name, a, b))
      if a != final:
        print('%s %s: portal (%s) is not the final signature (%s)' % (os.path.basename(path), name, a, final))
print('portal signatures: %d same, %d different' % (same, different))
