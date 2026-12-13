"""Dumps what the reference compiler's program model makes of every program that parses.

The output is the oracle for Logicanet's program model tests (test/Logicanet.Compiler.Tests). It reads the
manifests that dump_parse.py wrote (artifacts/reference/parse and .../quirks), and for every file whose outcome is
'rules' writes <out>/<corpus>/<path>.json with:

- "annotations": universe.Annotations(rules, {}).annotations, the annotations as the reference evaluates them
  (name -> [[subject, arguments], ...] in order; values type-tagged, see Tag), or "annotations_error" with the
  message if the reference rejects them;
- "direct_args_of" and "args_of": functors.Functors(rules), the predicate names each defined predicate mentions
  directly, and their transitive closure (sorted lists), or "functors_error".

and <out>/functions.json: the names the compiler treats as functions (expr_translate.QL.BasisFunctions()), and
<out>/manifest.json. Run from the repository root with Python 3.12 after dump_parse.py:

    python -X utf8 -B tools/reference/dump_model.py --logica D:/repos/logica --out artifacts/reference/model
"""

import argparse
import json
import os
import re
import subprocess
import sys

ANSI = re.compile(r'\x1b\[[0-9;]*m')


def Tag(value):
  """JSON values as json.loads returns them, with Python's types made explicit."""
  if value is None:
    return None
  if isinstance(value, bool):
    return {'bool': value}
  if isinstance(value, int):
    return {'int': str(value)}
  if isinstance(value, float):
    return {'float': repr(value)}
  if isinstance(value, str):
    return {'str': str(value)}
  if isinstance(value, list):
    return [Tag(v) for v in value]
  if isinstance(value, dict):
    return {'dict': [[str(k), Tag(v)] for k, v in value.items()]}
  raise TypeError('Unexpected value %r' % (value,))


def main():
  ap = argparse.ArgumentParser(description=__doc__.split('\n')[0])
  ap.add_argument('--logica', default=r'D:\repos\logica', help='Logica checkout')
  ap.add_argument('--out', required=True, help='output directory')
  ap.add_argument('--corpora', default='artifacts/reference', help='where dump_parse.py wrote its manifests')
  args = ap.parse_args()
  if sys.flags.utf8_mode != 1:
    sys.exit('Run with -X utf8.')

  root = os.path.abspath(args.logica)
  out = os.path.abspath(args.out)
  corpora = os.path.abspath(args.corpora)
  os.environ.pop('LOGICA_PARSER', None)
  sys.dont_write_bytecode = True
  sys.path.insert(0, root)
  # pylint: disable=import-outside-toplevel
  from parser_py import parse
  from compiler import universe
  from compiler import functors
  from compiler import expr_translate
  from compiler import rule_translate

  commit = subprocess.run(['git', '-C', root, 'rev-parse', 'HEAD'], capture_output=True, text=True,
                          check=True).stdout.strip()
  os.makedirs(out, exist_ok=True)
  with open(os.path.join(out, 'functions.json'), 'w', encoding='utf-8', newline='\n') as f:
    json.dump(sorted(expr_translate.QL.BasisFunctions()), f, indent=1)

  entries = []
  os.chdir(root)
  for corpus in ['parse', 'quirks']:
    with open(os.path.join(corpora, corpus, 'manifest.json'), encoding='utf-8') as f:
      manifest = json.load(f)
    sources = manifest.get('sources', manifest['reference'])
    for file in manifest['files']:
      if file['outcome'] != 'rules':
        continue
      rel = file['path']
      parse.TOO_MUCH = 'too much'
      with open(os.path.join(sources, rel), encoding='utf-8') as f:
        rules = parse.ParseFile(f.read())['rule']
      result = {}
      try:
        annotations = universe.Annotations(rules, {}).annotations
        result['annotations'] = {
            name: [[Tag(subject), Tag({k: v for k, v in values.items() if k != '__rule_text'})]
                   for subject, values in by_subject.items()]
            for name, by_subject in annotations.items()}
      except rule_translate.RuleCompileException as e:
        result['annotations_error'] = ANSI.sub('', str(e.message if hasattr(e, 'message') else e))
      try:
        f = functors.Functors(rules)
        result['direct_args_of'] = {p: sorted(a) for p, a in sorted(f.direct_args_of.items())}
        result['args_of'] = {p: sorted(a) for p, a in sorted(f.args_of.items())}
      except Exception as e:  # pylint: disable=broad-except
        result['functors_error'] = '%s: %s' % (type(e).__name__, ANSI.sub('', str(e)))
      target = os.path.join(out, corpus, rel + '.json')
      os.makedirs(os.path.dirname(target), exist_ok=True)
      with open(target, 'w', encoding='utf-8', newline='\n') as f:
        json.dump(result, f, indent=1, ensure_ascii=True)
      entries.append({'corpus': corpus, 'path': rel,
                      'annotations': 'error' if 'annotations_error' in result else 'ok',
                      'functors': 'error' if 'functors_error' in result else 'ok'})

  with open(os.path.join(out, 'manifest.json'), 'w', encoding='utf-8', newline='\n') as f:
    json.dump({'reference': root.replace('\\', '/'), 'commit': commit, 'files': entries}, f, indent=1)
  errors = sum(1 for e in entries if e['annotations'] == 'error' or e['functors'] == 'error')
  print('%d programs, %d with an error' % (len(entries), errors))


if __name__ == '__main__':
  main()
