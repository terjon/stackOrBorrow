/*
 * File: GameJsonSerializer.cs
 * Purpose: Provides shared System.Text.Json serialization defaults for Stack Or Borrow core models, actions, and events.
 * Structure:
 *   - GameJsonSerializer.DefaultOptions: Web-default JSON options configured with JsonStringEnumConverter
 */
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
