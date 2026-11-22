// A stream tokenizer for HCL, the language Terraform writes values in.
//
// Hand-written, as the GraphQL one is: no maintained CodeMirror package for HCL exists, and what is shown here is
// values as Terraform prints them in a plan (`name = value`, maps, lists, `(sensitive value)`), not modules to edit.
// What is wanted is colour, and that needs no parser.
//
// It highlights; it does not validate.

export const hclMode = {
  name: "hcl",

  token(stream) {
    if (stream.eatSpace()) return null;

    if (stream.match("#") || stream.match("//")) {
      stream.skipToEnd();
      return "comment";
    }

    // What Terraform prints in place of a value it marks sensitive: not a value, so not coloured as one.
    if (stream.match("(sensitive value)")) return "meta";

    // A quoted name is a map's key when an equals sign follows it, and a string otherwise.
    if (stream.peek() === '"') {
      stream.next();
      let escaped = false;
      let ch;
      while ((ch = stream.next()) != null) {
        if (ch === '"' && !escaped) break;
        escaped = !escaped && ch === "\\";
      }
      return stream.match(/^\s*=(?!=)/, false) ? "propertyName" : "string";
    }

    if (stream.match(/^-?\d+(\.\d+)?([eE][+-]?\d+)?/)) return "number";

    if (stream.match(/^(true|false)\b/)) return "bool";
    if (stream.match(/^null\b/)) return "atom";

    if (stream.match(/^[A-Za-z_][\w-]*/)) return stream.match(/^\s*=(?!=)/, false) ? "propertyName" : "variableName";

    if (stream.match("=")) return "operator";
    if (stream.match(/^[[\]{}(),.:]/)) return "punctuation";

    stream.next();
    return null;
  },

  languageData: {
    commentTokens: { line: "#" }
  }
};
