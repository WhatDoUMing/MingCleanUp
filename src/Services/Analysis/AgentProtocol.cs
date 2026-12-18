using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace MingCleanUp.Services;

public static class AgentProtocol
{
    static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter<AdviceTier>(JsonNamingPolicy.CamelCase, allowIntegerValues: false) }
    };

    public static string Payload(IReadOnlyList<AgentFacts> items) => JsonSerializer.Serialize(items, Options);

    public const string Schema = """
        {"type":"object","additionalProperties":false,"required":["items"],"properties":{"items":{"type":"array","items":{
          "type":"object","additionalProperties":false,"required":["id","tier","title","reason","check"],
          "properties":{"id":{"type":"string"},"tier":{"type":"string","enum":["rebuild","review","keep"]},
          "title":{"type":"string"},"reason":{"type":"string"},"check":{"type":"string"}}}}}}
        """;
}
