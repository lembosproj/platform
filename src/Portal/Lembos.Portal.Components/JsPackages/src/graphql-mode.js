// A stream tokenizer for GraphQL SDL.
//
// Hand-written rather than `cm6-graphql`, which brings the `graphql` package with it — a full parser and
// validator, for two read-only schema documents in the sample catalog. What is wanted here is colour, and
// SDL's lexical grammar is small enough that colour does not need a parser.
//
// It highlights; it does not validate. A malformed schema renders as plausible-looking text, which is the
// honest limit of a tokenizer and the reason this is not offered for editing.

const KEYWORDS = new Set([
  "type", "interface", "enum", "input", "union", "scalar", "schema", "extend",
  "implements", "directive", "fragment", "on", "query", "mutation", "subscription", "repeatable"
]);

const BUILTINS = new Set(["Int", "Float", "String", "Boolean", "ID"]);

export const graphqlMode = {
  name: "graphql",

  token(stream) {
    if (stream.eatSpace()) return null;

    // Comments run to end of line. SDL has no block comment.
    if (stream.peek() === "#") {
      stream.skipToEnd();
      return "comment";
    }

    // Block strings are the description syntax, so they are far more common here than in most languages.
    if (stream.match('"""')) {
      while (!stream.eol()) {
        if (stream.match('"""')) return "string";
        stream.next();
      }
      return "string";
    }

    if (stream.peek() === '"') {
      stream.next();
      let escaped = false;
      while (!stream.eol()) {
        const ch = stream.next();
        if (ch === '"' && !escaped) break;
        escaped = !escaped && ch === "\\";
      }
      return "string";
    }

    if (stream.match(/^-?\d+(\.\d+)?([eE][+-]?\d+)?/)) return "number";

    // A directive is its own colour: @deprecated reads differently from a field called deprecated.
    if (stream.peek() === "@") {
      stream.next();
      stream.eatWhile(/[\w_]/);
      return "meta";
    }

    if (stream.match(/^\$[\w_]+/)) return "variableName";

    if (stream.match(/^[_A-Za-z][_0-9A-Za-z]*/)) {
      const word = stream.current();
      if (KEYWORDS.has(word)) return "keyword";
      if (BUILTINS.has(word)) return "typeName";
      // Convention rather than grammar: SDL type names are capitalised, field names are not. Colouring on
      // the convention is wrong for a badly-named type and right for every well-named one.
      if (/^[A-Z]/.test(word)) return "typeName";
      return "propertyName";
    }

    if (stream.match(/^[!\[\]{}():=|&,.]/)) return "punctuation";

    stream.next();
    return null;
  }
};
