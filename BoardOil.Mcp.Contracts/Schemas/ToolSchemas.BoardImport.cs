namespace BoardOil.Mcp.Contracts.Schemas;

public static partial class ToolSchemas
{
    public const string BoardCreateWithImportInput = """
    {
      "type": "object",
      "properties": {
        "mode": { "type": "string", "enum": ["normal", "clone", "import"], "default": "normal", "description": "Use import to request an upload ticket for a board package ZIP." },
        "name": { "type": ["string", "null"], "maxLength": 120, "description": "Required in normal and clone modes. Import uses the package name when omitted, null, or blank." },
        "description": { "type": "string", "maxLength": 5000, "description": "Optional in normal and clone modes. Cloning inherits the source description when omitted. Supply an empty string to clear it." },
        "sourceBoardId": { "type": "integer", "minimum": 1, "description": "Required only in clone mode. Resolve from board_list." },
        "byteLength": { "type": "integer", "minimum": 1, "description": "Required only in import mode. Exact byte length of the ZIP." }
      },
      "oneOf": [
        {
          "properties": { "mode": { "const": "normal" }, "name": { "type": "string", "minLength": 1 } },
          "required": ["name"],
          "not": { "anyOf": [{ "required": ["sourceBoardId"] }, { "required": ["byteLength"] }] }
        },
        {
          "properties": { "mode": { "const": "clone" }, "name": { "type": "string", "minLength": 1 } },
          "required": ["mode", "name", "sourceBoardId"],
          "not": { "required": ["byteLength"] }
        },
        {
          "properties": { "mode": { "const": "import" } },
          "required": ["mode", "byteLength"],
          "not": { "anyOf": [{ "required": ["sourceBoardId"] }, { "required": ["description"] }] }
        }
      ],
      "additionalProperties": false
    }
    """;

    public static string BoardCreateWithImportOutput => $$"""
    {
      "type": "object",
      "oneOf": [
        {{BoardCreateOutput}},
        {
          "type": "object",
          "properties": {
            "url": { "type": "string", "format": "uri" },
            "method": { "type": "string", "enum": ["PUT"] },
            "headers": {
              "type": "object",
              "properties": {
                "Authorization": { "type": "string", "pattern": "^BoardOilBoardPackage ", "description": "Secret upload credential. Send it only as a header to the returned URL. Keep it out of logs and URLs." },
                "Content-Type": { "type": "string", "enum": ["application/zip"] }
              },
              "required": ["Authorization", "Content-Type"],
              "additionalProperties": false
            },
            "byteLength": { "type": "integer", "minimum": 1 },
            "expiresAtUtc": { "type": "string", "format": "date-time" }
          },
          "required": ["url", "method", "headers", "byteLength", "expiresAtUtc"],
          "additionalProperties": false
        }
      ]
    }
    """;
}
