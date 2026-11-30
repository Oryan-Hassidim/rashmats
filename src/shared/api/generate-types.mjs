import fs from "node:fs";
import path from "node:path";

const apiDir = import.meta.dirname;
const srcDir = path.resolve(apiDir, "../..");
const pagesDir = path.join(srcDir, "pages");
const inputPath = process.argv[2] ?? path.join(apiDir, "openapi.json");

const spec = JSON.parse(fs.readFileSync(inputPath, "utf8"));
const allSchemas = spec.components?.schemas ?? {};
const allPaths = spec.paths ?? {};

function refName(ref) {
  const parts = ref.split("/");
  return parts[parts.length - 1];
}

function collectRefs(node, seen) {
  if (!node || typeof node !== "object") return;
  if (Array.isArray(node)) {
    for (const item of node) collectRefs(item, seen);
    return;
  }
  if (typeof node.$ref === "string") {
    const name = refName(node.$ref);
    if (!seen.has(name)) {
      seen.add(name);
      collectRefs(allSchemas[name], seen);
    }
  }
  for (const val of Object.values(node)) {
    collectRefs(val, seen);
  }
}

function schemaToTs(schema, indent = "  ") {
  if (!schema || typeof schema !== "object") return "unknown";
  if (schema.$ref) return `components["schemas"][${JSON.stringify(refName(schema.$ref))}]`;
  if (Array.isArray(schema.enum)) {
    return schema.enum.map((v) => JSON.stringify(v)).join(" | ");
  }
  if (Array.isArray(schema.oneOf)) {
    return schema.oneOf.map((s) => schemaToTs(s, indent)).join(" | ");
  }
  if (Array.isArray(schema.anyOf)) {
    return schema.anyOf.map((s) => schemaToTs(s, indent)).join(" | ");
  }
  if (Array.isArray(schema.allOf)) {
    return schema.allOf.map((s) => schemaToTs(s, indent)).join(" & ");
  }
  if (Array.isArray(schema.type)) {
    return [...new Set(schema.type.map((t) => schemaToTs({ ...schema, type: t }, indent)))].join(" | ");
  }

  switch (schema.type) {
    case "string":
      return "string";
    case "integer":
    case "number":
      return "number";
    case "boolean":
      return "boolean";
    case "null":
      return "null";
    case "array":
      return `(${schemaToTs(schema.items, indent)})[]`;
    case "object": {
      const props = schema.properties ?? {};
      const required = new Set(schema.required ?? []);
      const keys = Object.keys(props);
      if (keys.length === 0) {
        return schema.additionalProperties ? "Record<string, unknown>" : "Record<string, never>";
      }
      const nextIndent = indent + "  ";
      const lines = keys.map((k) => {
        const isReq = required.has(k);
        const propType = schemaToTs(props[k], nextIndent);
        const safeKey = /^[A-Za-z_$][A-Za-z0-9_$]*$/.test(k) ? k : JSON.stringify(k);
        return isReq
          ? `${nextIndent}${safeKey}: ${propType};`
          : `${nextIndent}${safeKey}?: ${propType} | undefined;`;
      });
      return `{\n${lines.join("\n")}\n${indent}}`;
    }
    default:
      return "unknown";
  }
}

function contentToTs(content, indent) {
  if (!content) return "never";
  const media = content["application/json"] ?? content["text/plain"] ?? Object.values(content)[0];
  return media?.schema ? schemaToTs(media.schema, indent) : "unknown";
}

function emitSliceFile(outputPath, slicePaths) {
  const referencedSchemas = new Set();
  for (const methods of Object.values(slicePaths)) {
    collectRefs(methods, referencedSchemas);
  }

  const schemaNames = [...referencedSchemas].filter((n) => n in allSchemas).sort();
  const schemaLines = schemaNames.map(
    (name) => `    ${JSON.stringify(name)}: ${schemaToTs(allSchemas[name], "    ")};`
  );

  const pathLines = Object.entries(slicePaths).map(([routePath, methods]) => {
    const methodLines = Object.entries(methods).map(([method, op]) => {
      const reqBody = op.requestBody
        ? `      requestBody: ${contentToTs(op.requestBody.content, "      ")};`
        : null;
      const responses = op.responses ?? {};
      const respLines = Object.entries(responses).map(([code, resp]) => {
        return `        ${JSON.stringify(code)}: ${contentToTs(resp.content, "        ")};`;
      });
      const parts = [
        reqBody,
        `      responses: {\n${respLines.join("\n")}\n      };`,
      ].filter(Boolean);
      return `    ${method}: {\n${parts.join("\n")}\n    };`;
    });
    return `  ${JSON.stringify(routePath)}: {\n${methodLines.join("\n")}\n  };`;
  });

  const aliasLines = schemaNames
    .filter((name) => /^[A-Za-z_$][A-Za-z0-9_$]*$/.test(name))
    .map((name) => `export type ${name} = components["schemas"][${JSON.stringify(name)}];`);

  const output = `/* Auto-generated from OpenAPI spec — do not edit manually */

export interface components {
  schemas: {
${schemaLines.join("\n")}
  };
}

export interface paths {
${pathLines.join("\n")}
}

${aliasLines.join("\n")}
`;

  fs.writeFileSync(outputPath, output, "utf8");
  console.log(`Generated ${path.relative(srcDir, outputPath)} (${schemaNames.length} schemas, ${Object.keys(slicePaths).length} paths)`);
}

const pageDirs = fs.existsSync(pagesDir)
  ? new Set(fs.readdirSync(pagesDir, { withFileTypes: true }).filter((d) => d.isDirectory()).map((d) => d.name))
  : new Set();

const sliceGroups = new Map();
for (const page of pageDirs) {
  sliceGroups.set(page, {});
}
const sharedPaths = {};

for (const [routePath, methods] of Object.entries(allPaths)) {
  for (const [method, op] of Object.entries(methods)) {
    const tags = Array.isArray(op.tags) ? op.tags : [];
    const pageTag = tags.find((t) => pageDirs.has(t));
    const target = pageTag ? sliceGroups.get(pageTag) : sharedPaths;
    if (!target[routePath]) target[routePath] = {};
    target[routePath][method] = op;
  }
}

for (const [page, slicePaths] of sliceGroups.entries()) {
  if (Object.keys(slicePaths).length > 0) {
    emitSliceFile(path.join(pagesDir, page, "api.d.ts"), slicePaths);
  }
}

emitSliceFile(path.join(apiDir, "schema.d.ts"), sharedPaths);
