using System.Text.Json;
using System.Text.Json.Serialization;

namespace StackOrBorrow.Core.Serialization;

public static class GameJsonSerializer
{
    public static JsonSerializerOptions DefaultOptions { get; } = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = false,
        Converters = { new JsonStringEnumConverter() }
    };
}
