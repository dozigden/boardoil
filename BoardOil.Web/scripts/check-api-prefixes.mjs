import { globSync } from 'node:fs';
import { join } from 'node:path';
import ts from 'typescript';

const apiClientPattern = 'src/shared/api/**/*Api.ts';
const apiPrefixPattern = /^\/api\/([^/]+)/;

function findApiPrefixes(sourceFile) {
  const prefixes = new Set();

  function addPrefix(value) {
    const match = apiPrefixPattern.exec(value);
    if (match) {
      prefixes.add(`/api/${match[1]}`);
    }
  }

  function visit(node) {
    if (ts.isStringLiteralLike(node)) {
      addPrefix(node.text);
    } else if (ts.isTemplateExpression(node)) {
      addPrefix(node.head.text);
    }

    ts.forEachChild(node, visit);
  }

  visit(sourceFile);
  return prefixes;
}

function checkApiClients() {
  const files = globSync(apiClientPattern, { withFileTypes: true })
    .filter(entry => entry.isFile())
    .map(entry => join(entry.parentPath, entry.name))
    .sort();

  if (files.length === 0) {
    console.error(`No API client files matched ${apiClientPattern}.`);
    return 1;
  }

  const options = {
    target: ts.ScriptTarget.Latest,
    noResolve: true,
    noLib: true,
    types: []
  };
  const program = ts.createProgram(files, options);
  const diagnostics = program.getSyntacticDiagnostics();
  if (diagnostics.length > 0) {
    console.error(ts.formatDiagnostics(diagnostics, ts.createCompilerHost(options)).trimEnd());
    return 1;
  }

  let failed = false;
  for (const sourceFile of program.getSourceFiles()) {
    const prefixes = findApiPrefixes(sourceFile);
    if (prefixes.size > 1) {
      const found = [...prefixes].sort().join(', ');
      console.error(`${sourceFile.fileName}: API clients should target a single /api/* prefix per file. Found: ${found}.`);
      failed = true;
    }
  }
  return failed ? 1 : 0;
}

process.exitCode = checkApiClients();
