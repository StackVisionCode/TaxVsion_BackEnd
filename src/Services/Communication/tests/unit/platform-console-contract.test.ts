import { existsSync, readFileSync, readdirSync } from 'node:fs';
import { dirname, join, resolve } from 'node:path';
import { fileURLToPath } from 'node:url';
import ts from 'typescript';
import { describe, expect, it } from 'vitest';

/**
 * Contrato con la consola de plataforma (TaxOffix_PlatformConsole/contracts/platform-api.contract.json): las rutas
 * de Communication que llama la consola existen, lo que manda tiene dónde caer en el esquema zod y lo que lee sale
 * en la respuesta con el mismo tipo JSON. Se lee el código con el compilador de TypeScript (rutas de Fastify, tipo
 * de salida de `X.parse(request.body|query)` y tipo de cada `reply.send(...)` exitoso). Sin el repo de la consola,
 * se salta.
 */

const SERVICE_ROOT = resolve(dirname(fileURLToPath(import.meta.url)), '../..');
const ROUTES_DIR = join(SERVICE_ROOT, 'src/api/http/routes');

interface ManifestEndpoint {
  id: string;
  service: string;
  method: string;
  path: string;
  query: string[];
  request: Record<string, unknown> | null;
  response: string | null;
}

interface Manifest {
  endpoints: ManifestEndpoint[];
  types: Record<string, Record<string, string>>;
}

function manifestPath(): string | null {
  const configured = process.env['TAXOFFIX_CONSOLE_CONTRACT'];
  if (configured) return configured;
  for (let dir = SERVICE_ROOT; dirname(dir) !== dir; dir = dirname(dir)) {
    if (!existsSync(join(dir, 'TaxVision.slnx'))) continue;
    const path = join(dirname(dir), 'TaxOffix_PlatformConsole', 'contracts', 'platform-api.contract.json');
    return existsSync(path) ? path : null;
  }
  return null;
}

const MANIFEST = manifestPath();

/** `/a/:id/b` y `/a/{id}/b` → `/a/{}/b`. */
const normalize = (path: string): string =>
  '/' +
  path
    .replace(/^\/+|\/+$/g, '')
    .split('/')
    .map((s) => (s.startsWith(':') || s.startsWith('{') ? '{}' : s.toLowerCase()))
    .join('/');

interface Route {
  key: string;
  handler: ts.FunctionLikeDeclaration;
}

interface Expr {
  core: string;
  nullable: boolean;
  optional: boolean;
}

function parseExpr(text: string): Expr {
  let rest = text.trim();
  const optional = rest.endsWith('?');
  if (optional) rest = rest.slice(0, -1);
  const nullable = rest.endsWith(' | null');
  if (nullable) rest = rest.slice(0, -' | null'.length);
  return { core: rest, nullable, optional };
}

class Contract {
  readonly program: ts.Program;
  readonly checker: ts.TypeChecker;
  readonly routes = new Map<string, Route>();

  constructor() {
    const config = ts.readConfigFile(join(SERVICE_ROOT, 'tsconfig.json'), (p) => ts.sys.readFile(p));
    const parsed = ts.parseJsonConfigFileContent(config.config, ts.sys, SERVICE_ROOT);
    const files = readdirSync(ROUTES_DIR)
      .filter((f) => f.endsWith('.ts'))
      .map((f) => join(ROUTES_DIR, f));
    this.program = ts.createProgram(files, { ...parsed.options, noEmit: true });
    this.checker = this.program.getTypeChecker();
    for (const file of files) {
      const source = this.program.getSourceFile(file);
      if (source) this.collect(source);
    }
  }

  /** `app.get('/ruta', opciones?, handler)`: el último argumento función es el handler. */
  private collect(node: ts.Node): void {
    if (
      ts.isCallExpression(node) &&
      ts.isPropertyAccessExpression(node.expression) &&
      /^(get|post|put|patch|delete)$/.test(node.expression.name.text) &&
      node.arguments[0] &&
      ts.isStringLiteralLike(node.arguments[0])
    ) {
      const handler = [...node.arguments]
        .reverse()
        .find((a) => ts.isArrowFunction(a) || ts.isFunctionExpression(a));
      if (handler) {
        const key = `${node.expression.name.text.toUpperCase()} ${normalize(node.arguments[0].text)}`;
        this.routes.set(key, { key, handler: handler as ts.FunctionLikeDeclaration });
      }
    }
    ts.forEachChild(node, (child) => this.collect(child));
  }

  /** Tipo de salida de los `X.parse|safeParse(request.<source>)` del handler. */
  parsed(handler: ts.Node, source: 'body' | 'query'): ts.Type[] {
    const found: ts.Type[] = [];
    const visit = (node: ts.Node): void => {
      if (
        ts.isCallExpression(node) &&
        ts.isPropertyAccessExpression(node.expression) &&
        /^(parse|safeParse)$/.test(node.expression.name.text) &&
        node.arguments[0] &&
        ts.isPropertyAccessExpression(node.arguments[0]) &&
        node.arguments[0].name.text === source
      ) {
        const schema = this.checker.getTypeAtLocation(node.expression.expression);
        const parse = schema.getProperty('parse');
        const signature = parse
          ? this.checker.getTypeOfSymbolAtLocation(parse, node).getCallSignatures()[0]
          : undefined;
        if (signature) found.push(this.checker.getReturnTypeOfSignature(signature));
      }
      ts.forEachChild(node, visit);
    };
    visit(handler);
    return found;
  }

  /** Argumento de cada `reply.send(x)` o `reply.code(2xx).send(x)`; sin argumento → null. */
  successes(handler: ts.Node): (ts.Type | null)[] {
    const found: (ts.Type | null)[] = [];
    const visit = (node: ts.Node): void => {
      if (
        ts.isCallExpression(node) &&
        ts.isPropertyAccessExpression(node.expression) &&
        node.expression.name.text === 'send'
      ) {
        const target = node.expression.expression;
        const direct = ts.isIdentifier(target) && target.text === 'reply';
        const withCode =
          ts.isCallExpression(target) &&
          ts.isPropertyAccessExpression(target.expression) &&
          /^(code|status)$/.test(target.expression.name.text) &&
          target.arguments[0] !== undefined &&
          ts.isNumericLiteral(target.arguments[0]) &&
          Number(target.arguments[0].text) < 300;
        if (direct || withCode) {
          const arg = node.arguments[0];
          found.push(arg ? this.checker.getTypeAtLocation(arg) : null);
        }
      }
      ts.forEachChild(node, visit);
    };
    visit(handler);
    return found;
  }
}

/** Compara la gramática del manifiesto con los tipos de TypeScript del servicio. */
class Shapes {
  readonly errors: string[] = [];
  private readonly seen = new Set<string>();

  constructor(
    private readonly checker: ts.TypeChecker,
    private readonly types: Manifest['types'],
  ) {}

  private parts(type: ts.Type): ts.Type[] {
    return type.isUnion() ? type.types : [type];
  }

  private canBeNull(type: ts.Type): boolean {
    return this.parts(type).some((t) => (t.flags & ts.TypeFlags.Null) !== 0);
  }

  private canBeAbsent(type: ts.Type): boolean {
    return this.parts(type).some((t) => (t.flags & ts.TypeFlags.Undefined) !== 0);
  }

  private core(type: ts.Type): ts.Type[] {
    return this.parts(type).filter((t) => (t.flags & (ts.TypeFlags.Null | ts.TypeFlags.Undefined)) === 0);
  }

  private describe(types: ts.Type[]): string {
    return types.map((t) => this.checker.typeToString(t)).join(' | ');
  }

  private isDate(type: ts.Type): boolean {
    return type.getSymbol()?.getName() === 'Date';
  }

  private kind(types: ts.Type[]): 'string' | 'number' | 'boolean' | 'array' | 'object' | 'mixed' | 'unknown' {
    if (types.length === 0) return 'unknown';
    const kinds = new Set(
      types.map((t) => {
        if (t.flags & (ts.TypeFlags.Any | ts.TypeFlags.Unknown)) return 'unknown';
        if (t.flags & ts.TypeFlags.StringLike || this.isDate(t)) return 'string';
        if (t.flags & ts.TypeFlags.NumberLike) return 'number';
        if (t.flags & ts.TypeFlags.BooleanLike) return 'boolean';
        if (this.checker.isArrayType(t) || this.checker.isTupleType(t)) return 'array';
        return 'object';
      }),
    );
    if (kinds.has('unknown')) return 'unknown';
    return kinds.size === 1 ? ([...kinds][0] as 'string') : 'mixed';
  }

  response(text: string, type: ts.Type, where: string): void {
    const expr = parseExpr(text);
    const types = this.core(type);
    const kind = this.kind(types);
    if (expr.core === 'unknown' || expr.core === 'null' || kind === 'unknown') return;
    if (expr.core.endsWith('[]')) {
      if (kind !== 'array') {
        this.errors.push(`${where}: la consola espera una lista y el servicio manda ${this.describe(types)}`);
        return;
      }
      const element = this.checker.getTypeArguments(types[0] as ts.TypeReference)[0];
      if (element) this.response(expr.core.slice(0, -2), element, `${where}[]`);
      return;
    }
    if (expr.core === 'string' || expr.core === 'number' || expr.core === 'boolean') {
      if (kind !== expr.core) {
        this.errors.push(
          `${where}: la consola espera ${expr.core} y el servicio manda ${this.describe(types)}`,
        );
      }
      return;
    }
    if (expr.core.startsWith('enum<')) {
      if (kind !== 'string') {
        this.errors.push(
          `${where}: la consola espera texto (enum) y el servicio manda ${this.describe(types)}`,
        );
        return;
      }
      const literals = types.filter((t) => t.isStringLiteral()).map((t) => (t as ts.StringLiteralType).value);
      if (literals.length === types.length) {
        const missing = expr.core
          .slice(5, -1)
          .split('|')
          .filter((v) => !literals.includes(v));
        if (missing.length > 0)
          this.errors.push(`${where}: el servicio no manda los valores ${missing.join(', ')}`);
      }
      return;
    }
    if (expr.core.startsWith('map<')) {
      if (kind !== 'object')
        this.errors.push(`${where}: la consola espera un objeto y el servicio manda ${this.describe(types)}`);
      return;
    }
    const fields = this.types[expr.core];
    if (!fields) {
      this.errors.push(`${where}: el manifiesto no define el tipo ${expr.core}`);
      return;
    }
    if (kind !== 'object') {
      this.errors.push(
        `${where}: la consola espera el objeto ${expr.core} y el servicio manda ${this.describe(types)}`,
      );
      return;
    }
    const key = `${expr.core}@${this.describe(types)}`;
    if (this.seen.has(key)) return;
    this.seen.add(key);
    const target = types[0];
    if (!target) return;
    for (const [field, fieldText] of Object.entries(fields)) {
      const fieldExpr = parseExpr(fieldText);
      const property = target.getProperty(field);
      if (!property) {
        if (!fieldExpr.optional) this.errors.push(`${where}.${field}: el servicio no lo manda`);
        continue;
      }
      const propertyType = this.checker.getTypeOfSymbol(property);
      if (this.kind(this.core(propertyType)) === 'unknown' && this.core(propertyType).length > 0) continue;
      if (propertyType.getCallSignatures().length > 0) {
        this.errors.push(`${where}.${field}: es una función en el servicio (no se serializa)`);
        continue;
      }
      this.response(fieldText.replace(/\?$/, ''), propertyType, `${where}.${field}`);
      const absent = this.canBeAbsent(propertyType) || (property.flags & ts.SymbolFlags.Optional) !== 0;
      if (!fieldExpr.nullable && !fieldExpr.optional && fieldExpr.core !== 'unknown') {
        if (this.canBeNull(propertyType)) {
          this.errors.push(
            `${where}.${field}: el servicio lo puede mandar null y la consola no lo espera null`,
          );
        } else if (absent) {
          this.errors.push(`${where}.${field}: el servicio lo puede omitir y la consola lo espera siempre`);
        }
      }
    }
  }

  /** Lo que manda la consola debe existir en la salida del esquema (zod quita lo desconocido en silencio). */
  request(shape: Record<string, unknown>, type: ts.Type, where: string): void {
    for (const [field, value] of Object.entries(shape)) {
      const property = type.getProperty(field);
      if (!property) {
        this.errors.push(`${where}.${field}: el esquema no tiene ese campo (se ignora)`);
        continue;
      }
      if (typeof value !== 'string') continue;
      const expected = parseExpr(value).core;
      const actual = this.kind(this.core(this.checker.getTypeOfSymbol(property)));
      if (['string', 'number', 'boolean'].includes(expected) && actual !== 'unknown' && actual !== expected) {
        this.errors.push(`${where}.${field}: la consola manda ${expected} y el esquema espera ${actual}`);
      }
    }
  }
}

describe.skipIf(!MANIFEST)('PlatformConsoleContract', () => {
  it('matches the communication endpoints the console calls', () => {
    // Ruta configurada a mano que no existe: error de configuración, no se salta.
    expect(
      existsSync(MANIFEST ?? ''),
      `TAXOFFIX_CONSOLE_CONTRACT apunta a un archivo que no existe: ${MANIFEST}`,
    ).toBe(true);
    const manifest = JSON.parse(readFileSync(MANIFEST ?? '', 'utf8')) as Manifest;
    const endpoints = manifest.endpoints.filter((e) => e.service === 'Communication');
    expect(endpoints.length).toBeGreaterThan(0);

    const contract = new Contract();
    const shapes = new Shapes(contract.checker, manifest.types);
    for (const endpoint of endpoints) {
      const route = contract.routes.get(`${endpoint.method} ${normalize(endpoint.path)}`);
      if (!route) {
        shapes.errors.push(`${endpoint.id}: Communication no tiene esa ruta`);
        continue;
      }

      const queries = contract.parsed(route.handler, 'query');
      if (endpoint.query.length > 0) {
        if (queries.length === 0)
          shapes.errors.push(`${endpoint.id}: la consola manda query y la ruta no la lee`);
        for (const name of endpoint.query) {
          if (queries.length > 0 && !queries.some((q) => q.getProperty(name))) {
            shapes.errors.push(`${endpoint.id} query ${name}: el esquema no lo lee (se ignora)`);
          }
        }
      }

      const request = endpoint.request ?? {};
      if (Object.keys(request).length > 0) {
        const [body] = contract.parsed(route.handler, 'body');
        if (!body) shapes.errors.push(`${endpoint.id}: la consola manda cuerpo y la ruta no lo lee`);
        else shapes.request(request, body, `${endpoint.id} cuerpo`);
      }

      const response = endpoint.response;
      if (response) {
        const candidates = contract.successes(route.handler).filter((t): t is ts.Type => t !== null);
        if (candidates.length === 0) {
          shapes.errors.push(
            `${endpoint.id}: la ruta no responde con cuerpo y la consola lee ${endpoint.response}`,
          );
          continue;
        }
        // Con varias respuestas exitosas (p. ej. vista de cliente y de agente), basta con que una cumpla.
        const attempts = candidates.map((type) => {
          const attempt = new Shapes(contract.checker, manifest.types);
          attempt.response(response, type, endpoint.id);
          return attempt.errors;
        });
        const best = attempts.find((errors) => errors.length === 0) ?? attempts[0] ?? [];
        shapes.errors.push(...best);
      }
    }

    expect(
      shapes.errors,
      `Contrato con la consola, servicio Communication:\n${shapes.errors.join('\n')}`,
    ).toEqual([]);
  }, 120_000);
});
