"""Dumps what the reference parser makes of every .l file in a Logica checkout.

The output is the oracle for Logicanet's parser tests (test/Logicanet.Syntax.Tests). For each file it
writes <out>/<path>.json:

- on success, exactly what `logica.py <file> parse` prints: json.dumps(rules, sort_keys=True, indent=' ');
- on a ParsingException, a JSON object with the message, the ShowMessage() text and the location pieces;
- on any other exception (the reference crashes), the exception type and text.

and <out>/manifest.json listing every file with its outcome, the reference commit and the time it took.

Run it with the interpreter the reference uses (Python 3.12), in UTF-8 mode and without writing bytecode
into the checkout:

    python -X utf8 -B tools/reference/dump_parse.py --logica D:/repos/logica --out artifacts/reference/parse

With --sources DIR it parses the .l files under DIR instead (the quirk corpus,
test/Logicanet.Syntax.Tests/Quirks); imports still resolve against the checkout.

Each file is parsed as `logica.py` would in a fresh process: the import root is '' with the checkout as the
current directory, LOGICA_PARSER is unset (Python parser), and the parser's process-global "fun mode"
(TOO_MUCH) is reset before every file. Sources are read as UTF-8 with universal newlines; imported files go
through the reference's own open(), which -X utf8 makes UTF-8 as well.
"""

import argparse
import io
import json
import os
import subprocess
import sys
import time


def main():
  ap = argparse.ArgumentParser(description=__doc__.split('\n')[0])
  ap.add_argument('--logica', default=r'D:\repos\logica', help='Logica checkout')
  ap.add_argument('--out', required=True, help='output directory')
  ap.add_argument('--sources', help='parse the .l files under this directory instead of the checkout\'s '
                  '(imports still resolve against the checkout)')
  ap.add_argument('files', nargs='*', help='only these files (paths relative to the checkout)')
  args = ap.parse_args()

  if sys.flags.utf8_mode != 1:
    sys.exit('Run with -X utf8: the reference reads imported files with open() and the locale encoding.')

  root = os.path.abspath(args.logica)
  sources = os.path.abspath(args.sources or args.logica)
  out = os.path.abspath(args.out)
  os.environ.pop('LOGICA_PARSER', None)
  sys.dont_write_bytecode = True
  sys.path.insert(0, root)
  from parser_py import parse  # pylint: disable=import-outside-toplevel

  commit = subprocess.run(['git', '-C', root, 'rev-parse', 'HEAD'], capture_output=True, text=True,
                          check=True).stdout.strip()
  files = args.files or sorted(_LogicaFiles(sources))
  os.chdir(root)

  entries = []
  for rel in files:
    parse.TOO_MUCH = 'too much'
    with open(os.path.join(sources, rel), encoding='utf-8') as f:
      text = f.read()
    entry = {'path': rel}
    started = time.perf_counter()
    try:
      rules = parse.ParseFile(text)['rule']
      result = json.dumps(rules, sort_keys=True, indent=' ')
      entry['outcome'] = 'rules'
      entry['rules'] = len(rules)
    except parse.ParsingException as e:
      shown = io.StringIO()
      e.ShowMessage(stream=shown)
      result = json.dumps({'message': str(e), 'location': list(e.location.Pieces()),
                           'show_message': shown.getvalue()}, sort_keys=True, indent=' ')
      entry['outcome'] = 'parsing_exception'
    except Exception as e:  # pylint: disable=broad-except
      result = json.dumps({'exception': type(e).__name__, 'text': str(e)}, sort_keys=True, indent=' ')
      entry['outcome'] = 'crash'
    entry['seconds'] = round(time.perf_counter() - started, 4)
    target = os.path.join(out, rel + '.json')
    os.makedirs(os.path.dirname(target), exist_ok=True)
    with open(target, 'w', encoding='utf-8', newline='\n') as f:
      f.write(result)
    entries.append(entry)
    print('%-9s %7.3fs  %s' % (entry['outcome'], entry['seconds'], rel), flush=True)

  manifest = {'reference': root.replace('\\', '/'), 'sources': sources.replace('\\', '/'), 'commit': commit,
              'python': sys.version.split()[0], 'files': entries}
  with open(os.path.join(out, 'manifest.json'), 'w', encoding='utf-8', newline='\n') as f:
    json.dump(manifest, f, indent=1)
  counts = {}
  for e in entries:
    counts[e['outcome']] = counts.get(e['outcome'], 0) + 1
  print(counts, 'total %.1fs' % sum(e['seconds'] for e in entries))


def _LogicaFiles(root):
  for directory, subdirs, names in os.walk(root):
    subdirs[:] = [d for d in subdirs if not d.startswith('.')]
    for name in names:
      if name.endswith('.l'):
        yield os.path.relpath(os.path.join(directory, name), root).replace('\\', '/')


if __name__ == '__main__':
  main()
