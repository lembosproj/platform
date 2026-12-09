// Schema-aware GraphQL for an editor someone types a query in: completion, checking against the schema, and the
// grammar that both need. Loaded only by such an editor, as a chunk of its own, because the `graphql` package it
// brings is a fifth of the size of everything else the editor bundle holds.
//
// The read-only schema viewer keeps the hand-written tokenizer in graphql-mode.js: colour is all it needs.

import { graphql } from "cm6-graphql";
import { buildSchema } from "graphql";

// One fetch and one build per schema address for the life of the page. The address carries the schema's digest,
// so a new release is a new address.
const schemas = new Map();

function schemaAt(url) {
  if (!schemas.has(url)) {
    const loading = fetch(url, { credentials: "same-origin" })
      .then(response => {
        if (!response.ok) throw new Error(`The schema answered ${response.status}.`);
        return response.text();
      })
      // assumeValidSDL: the schema is the platform's own published contract, checked when it was exported.
      .then(sdl => buildSchema(sdl, { assumeValidSDL: true }));

    // Dropped on failure, so the next editor opened tries again rather than inheriting one bad fetch.
    loading.catch(() => schemas.delete(url));
    schemas.set(url, loading);
  }

  return schemas.get(url);
}

/**
 * The extensions for a query editor checked against the schema at `url`. Without a schema — the fetch failed —
 * it still colours and completes keywords, so the editor is never worse than a text box.
 */
export async function graphqlSupport(url) {
  let schema;
  try {
    schema = await schemaAt(url);
  } catch {
    schema = undefined;
  }

  return graphql(schema);
}
