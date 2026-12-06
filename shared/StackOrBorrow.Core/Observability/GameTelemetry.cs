/*
 * File: GameTelemetry.cs
 * Purpose: Exposes the shared OpenTelemetry/System.Diagnostics ActivitySource used to trace Stack Or Borrow engine operations.
 * Structure:
 *   - GameTelemetry: Static holder for EngineSourceName and EngineActivitySource
 */
using System.Diagnostics;

namespace StackOrBorrow.Core.Observability;

public static class GameTelemetry
{
    public const string EngineSourceName = "StackOrBorrow.Engine";
    public static readonly ActivitySource EngineActivitySource = new(EngineSourceName, "1.0.0");
}
