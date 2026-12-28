using System.Text.Json.Serialization;

namespace Babel.Models;

public sealed class GlossaryFile
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = string.Empty;

    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;

    [JsonPropertyName("language")]
    public string Language { get; set; } = "ja";

    [JsonPropertyName("description")]
    public string Description { get; set; } = string.Empty;

    [JsonPropertyName("entries")]
    public List<GlossaryEntry> Entries { get; set; } = [];
}

public sealed class GlossaryEntry
{
    [JsonPropertyName("term")]
    public string Term { get; set; } = string.Empty;

    [JsonPropertyName("meaning")]
    public string Meaning { get; set; } = string.Empty;

    [JsonPropertyName("category")]
    public string? Category { get; set; }

    [JsonPropertyName("match")]
    public string? Match { get; set; }

    [JsonPropertyName("context")]
    public string? Context { get; set; }

    [JsonPropertyName("enAliases")]
    public string[]? EnAliases { get; set; }
}

public sealed record LoadedGlossary(
    string Id,
    string Name,
    string Language,
    string Description,
    bool IsBuiltIn,
    bool OverridesBuiltIn,
    string FilePath,
    IReadOnlyList<GlossaryEntry> Entries);
